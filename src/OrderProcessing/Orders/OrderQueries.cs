using Microsoft.EntityFrameworkCore;
using OrderProcessing.Audit;
using OrderProcessing.Platform;
using OrderProcessing.Platform.Database;
using OrderProcessing.Products;

namespace OrderProcessing.Orders;

public sealed record OrderLineView(Guid ProductId, string ProductName, int Quantity, decimal UnitPrice, decimal LineTotal);

/// <summary>An order with its lines. Only an Admin gets the ID of the customer (A-020).</summary>
public sealed record OrderView(
    Guid Id, Guid? CustomerId, string Status, string Currency, decimal Total, DateTime CreatedAt, DateTime UpdatedAt,
    IReadOnlyList<OrderLineView> Lines);

/// <summary>An order in a list, without its lines.</summary>
public sealed record OrderSummary(
    Guid Id, Guid? CustomerId, string Status, string Currency, decimal Total, DateTime CreatedAt, DateTime UpdatedAt);

/// <summary>Reads orders (FR-002, FR-005). The owner is a condition inside each query, and empty for an Admin (SEC-003).</summary>
public sealed class OrderQueries(
    TransactionRunner transactions, AuditWriter audit, TimeProvider clock, AppSettings settings, RequestInfo request)
{
    public async Task<Result<OrderView>> GetAsync(Guid orderId, Guid? owner, CancellationToken cancellationToken)
    {
        await using (var db = await transactions.OpenAsync(cancellationToken))
        {
            if (await FindAsync(db, orderId, owner, cancellationToken) is { } order)
            {
                return order;
            }
        }

        return await RefuseUnknownAsync(orderId, cancellationToken);
    }

    public async Task<PageView<OrderSummary>> ListAsync(
        Guid? owner, OrderStatus? status, PageRequest page, CancellationToken cancellationToken)
    {
        await using var db = await transactions.OpenAsync(cancellationToken);
        var orders = OwnedBy(db, owner);
        if (status is not null)
        {
            orders = orders.Where(order => order.Status == status);
        }

        var total = await orders.CountAsync(cancellationToken);
        if (page.OffsetIn(total) is not { } offset)
        {
            return new PageView<OrderSummary>([], page.Page, page.Size, total);
        }

        var items = await orders.OrderByDescending(order => order.CreatedAt).ThenByDescending(order => order.Id)
            .Skip(offset).Take(page.Size).ToListAsync(cancellationToken);
        return new PageView<OrderSummary>([.. items.Select(Summary)], page.Page, page.Size, total);
    }

    /// <summary>Reads an order on the connection of the caller, or gives null if it does not exist for this owner.</summary>
    public async Task<OrderView?> FindAsync(AppDbContext db, Guid orderId, Guid? owner, CancellationToken cancellationToken)
    {
        var order = await OwnedBy(db, owner).Include(order => order.Lines)
            .SingleOrDefaultAsync(order => order.Id == orderId, cancellationToken);
        return order is null ? null : await ViewAsync(db, order, cancellationToken);
    }

    public async Task<OrderView> ViewAsync(AppDbContext db, Order order, CancellationToken cancellationToken)
    {
        var names = await ProductCatalog.GetNamesAsync(
            db, [.. order.Lines.Select(line => line.ProductId)], cancellationToken);
        return View(order, names);
    }

    public OrderView View(Order order, IReadOnlyDictionary<Guid, string> productNames) => new(
        order.Id, VisibleCustomer(order), order.Status.Name, settings.CurrencyCode, order.Total, order.CreatedAt, order.UpdatedAt,
        [.. order.Lines.OrderBy(line => line.Position).Select(line => new OrderLineView(
            line.ProductId, productNames[line.ProductId], line.Quantity, line.UnitPrice, line.LineTotal))]);

    /// <summary>
    /// An order of somebody else is answered exactly like an unknown one. Only the audit log tells them apart: it gets
    /// an entry if the order exists (SEC-003, SEC-006).
    /// </summary>
    public async Task<Refusal> RefuseUnknownAsync(Guid orderId, CancellationToken cancellationToken)
    {
        bool exists;
        await using (var db = await transactions.OpenAsync(cancellationToken))
        {
            exists = await db.Set<Order>().AnyAsync(order => order.Id == orderId, cancellationToken);
        }

        if (exists)
        {
            await audit.WriteRefusalAsync(new AuditEntry
            {
                At = clock.NowUtc(),
                Kind = AuditKinds.AccessRefused,
                Actor = AuditActors.Account,
                ReferenceNumber = request.ReferenceNumber,
                AccountId = request.SignedInAccountId,
                OrderId = orderId,
            });
        }

        return Refusal.NotFound;
    }

    private static IQueryable<Order> OwnedBy(AppDbContext db, Guid? owner)
    {
        var orders = db.Set<Order>().AsNoTracking();
        return owner is null ? orders : orders.Where(order => order.CustomerId == owner);
    }

    private OrderSummary Summary(Order order) => new(
        order.Id, VisibleCustomer(order), order.Status.Name, settings.CurrencyCode, order.Total, order.CreatedAt, order.UpdatedAt);

    private Guid? VisibleCustomer(Order order) => request.SeesAllRecords ? order.CustomerId : null;
}
