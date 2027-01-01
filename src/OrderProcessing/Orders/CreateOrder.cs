using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OrderProcessing.Platform;
using OrderProcessing.Platform.Database;
using OrderProcessing.Products;

namespace OrderProcessing.Orders;

/// <param name="IsNew">False if a repeated request got the order that was saved before.</param>
public sealed record PlacedOrder(OrderView Order, bool IsNew);

/// <summary>
/// Places an order (FR-001, FR-008). The order of the checks decides which answer a caller gets: known key, limits,
/// unknown product, product not active, price. The form of the request was checked before.
/// </summary>
public sealed class CreateOrder(
    TransactionRunner transactions, OrderQueries queries, TimeProvider clock, AppSettings settings)
{
    public async Task<Result<PlacedOrder>> RunAsync(
        Guid customerId, IReadOnlyList<NewOrderLine> lines, string? requestKey, CancellationToken cancellationToken)
    {
        try
        {
            return await RunOnceAsync(customerId, lines, requestKey, cancellationToken);
        }
        catch (Exception failure) when (DatabaseFailures.IsUniqueViolation(failure, OrderTable.UniqueRequestKey))
        {
            // An equal request was saved at the same moment. Now its order can be found by the key.
            return await RunOnceAsync(customerId, lines, requestKey, cancellationToken);
        }
    }

    private Task<Result<PlacedOrder>> RunOnceAsync(
        Guid customerId, IReadOnlyList<NewOrderLine> lines, string? requestKey, CancellationToken cancellationToken) =>
        transactions.RunAsync<PlacedOrder>(async (db, ct) =>
        {
            if (await FindRepeatedAsync(db, customerId, lines, requestKey, ct) is { } repeated)
            {
                return repeated;
            }

            if (CheckLimits(lines) is { } tooMuch)
            {
                return tooMuch;
            }

            var products = await ProductCatalog.LockForOrderAsync(db, [.. lines.Select(line => line.ProductId)], ct);
            if (CheckProducts(lines, products) is { } refusal)
            {
                // The equal request may have been saved while this one waited for the products. Then its order is the
                // right answer, and not the new price or the deactivated product.
                return await FindRepeatedAsync(db, customerId, lines, requestKey, ct) ?? refusal;
            }

            var order = NewOrderOf(customerId, lines, requestKey, products);
            db.Set<Order>().Add(order);
            await db.SaveChangesAsync(ct);
            return new PlacedOrder(queries.View(order, products.ToDictionary(pair => pair.Key, pair => pair.Value.Name)), IsNew: true);
        }, cancellationToken);

    /// <summary>Gives the first order of this key, a refusal if the key was used for other lines, or null if the key is new.</summary>
    private async Task<Result<PlacedOrder>?> FindRepeatedAsync(
        AppDbContext db, Guid customerId, IReadOnlyList<NewOrderLine> lines, string? requestKey, CancellationToken cancellationToken)
    {
        if (requestKey is null)
        {
            return null;
        }

        var first = await db.Set<Order>().AsNoTracking().Include(order => order.Lines)
            .SingleOrDefaultAsync(order => order.CustomerId == customerId && order.RequestKey == requestKey, cancellationToken);
        if (first is null)
        {
            return null;
        }

        // An order is saved only if the expected price is the current one, so the stored price is the expected price of
        // the first request (D-009). The order of the lines does not count.
        var isSame = first.Lines.Select(line => new NewOrderLine(line.ProductId, line.Quantity, line.UnitPrice)).ToHashSet()
            .SetEquals(lines);
        return isSame
            ? new PlacedOrder(await queries.ViewAsync(db, first, cancellationToken), IsNew: false)
            : Refusal.RequestKeyReused;
    }

    private Refusal? CheckLimits(IReadOnlyList<NewOrderLine> lines)
    {
        var errors = new List<FieldError>();
        if (lines.Count > settings.MaxOrderLines)
        {
            errors.Add(new FieldError("lines", string.Create(CultureInfo.InvariantCulture, $"1 to {settings.MaxOrderLines} lines")));
        }

        for (var index = 0; index < lines.Count; index++)
        {
            if (lines[index].Quantity > settings.MaxLineQuantity)
            {
                errors.Add(new FieldError(
                    string.Create(CultureInfo.InvariantCulture, $"lines[{index}].quantity"), NewOrder.QuantityRule(settings.MaxLineQuantity)));
            }
        }

        return errors.Count == 0 ? null : Refusal.InvalidInput(errors);
    }

    /// <summary>Each refusal names every product that is the reason for it.</summary>
    private Refusal? CheckProducts(IReadOnlyList<NewOrderLine> lines, IReadOnlyDictionary<Guid, LockedProduct> products)
    {
        var unknown = lines.Where(line => !products.ContainsKey(line.ProductId)).ToList();
        if (unknown.Count > 0)
        {
            return Refusal.UnknownProduct([.. unknown.Select(line => new RefusedProduct(line.ProductId))]);
        }

        var notActive = lines.Where(line => !products[line.ProductId].IsActive).ToList();
        if (notActive.Count > 0)
        {
            return Refusal.ProductNotActive([.. notActive.Select(line => new RefusedProduct(line.ProductId))]);
        }

        var changed = lines.Where(line => products[line.ProductId].Price != line.ExpectedPrice).ToList();
        return changed.Count == 0
            ? null
            : Refusal.PriceChanged([.. changed.Select(line =>
                new RefusedProduct(line.ProductId, products[line.ProductId].Price, settings.CurrencyCode))]);
    }

    /// <summary>The unit price comes from the locked product, never from the caller (BR-005, BR-019).</summary>
    private Order NewOrderOf(
        Guid customerId, IReadOnlyList<NewOrderLine> lines, string? requestKey, IReadOnlyDictionary<Guid, LockedProduct> products)
    {
        var now = clock.NowUtc();
        var orderLines = lines.Select((line, index) => new OrderLine
        {
            ProductId = line.ProductId,
            Position = index + 1,
            Quantity = line.Quantity,
            UnitPrice = products[line.ProductId].Price,
        }).ToList();
        return new Order
        {
            Id = Guid.CreateVersion7(),
            CustomerId = customerId,
            Status = OrderStatus.Pending,
            Total = orderLines.Sum(line => line.LineTotal),
            RequestKey = requestKey,
            CreatedAt = now,
            UpdatedAt = now,
            Lines = orderLines,
        };
    }
}
