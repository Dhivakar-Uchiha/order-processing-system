using Microsoft.EntityFrameworkCore;
using OrderProcessing.Audit;
using OrderProcessing.Platform;
using OrderProcessing.Platform.Database;

namespace OrderProcessing.Products;

public sealed record ProductView(Guid Id, string Name, decimal Price, string Currency, bool IsActive);

/// <summary>What an order needs to know about a product. It cannot change until the transaction of the order ends.</summary>
public sealed record LockedProduct(string Name, decimal Price, bool IsActive);

/// <summary>Views and changes the products (FR-009 to FR-011), and holds them still while an order is saved (BR-014).</summary>
public sealed class ProductCatalog(TransactionRunner transactions, TimeProvider clock, AppSettings settings, RequestInfo request)
{
    /// <summary>
    /// The first number of all queue locks of products. PostgreSQL keeps locks of two numbers apart from the locks of one
    /// number that the job and the setup take.
    /// </summary>
    private const int QueueLockKey = 411_002_003;

    /// <summary>
    /// Products share this many queue locks, so that large orders of many callers cannot fill the lock table of PostgreSQL.
    /// Two products with the same number only wait for each other a little more often than needed.
    /// </summary>
    private const int QueueLocks = 128;

    private static readonly (string Name, decimal Price)[] Samples =
    [
        ("Sample desk lamp", 24.90m),
        ("Sample notebook", 3.20m),
        ("Sample office chair", 189.00m),
        ("Sample pen set", 10.50m),
        ("Sample water bottle", 15.75m),
    ];

    /// <summary>
    /// Locks the products until the transaction of the caller ends. Other orders can hold them too, but a change of a
    /// price or a deactivation waits. All callers lock in the order of the ID, so nobody waits in a circle (BR-018).
    /// The queue locks come first: a row lock alone would let new orders pass a waiting change again and again. The rows
    /// are read by a statement of its own, so it sees what a change has saved while this order was waiting.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, LockedProduct>> LockForOrderAsync(
        AppDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        // The function runs for each number in the order of the array: sorted, so nobody waits in a circle here either.
        var queues = ids.Select(QueueOf).Distinct().Order().ToArray();
        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock_shared({QueueLockKey}, number) FROM unnest({queues}) AS number", cancellationToken);

        var wanted = ids.ToArray();
        var products = await db.Set<Product>()
            .FromSql($"SELECT id, name, price, is_active, created_at FROM products WHERE id = ANY({wanted}) ORDER BY id FOR SHARE")
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        return products.ToDictionary(
            product => product.Id,
            product => new LockedProduct(product.Name, product.Price, product.IsActive));
    }

    public static async Task<IReadOnlyDictionary<Guid, string>> GetNamesAsync(
        AppDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        await db.Set<Product>().Where(product => ids.Contains(product.Id))
            .Select(product => new { product.Id, product.Name })
            .ToDictionaryAsync(product => product.Id, product => product.Name, cancellationToken);

    public async Task<PageView<ProductView>> ListAsync(bool withInactive, PageRequest page, CancellationToken cancellationToken)
    {
        await using var db = await transactions.OpenAsync(cancellationToken);
        var products = db.Set<Product>().AsNoTracking().Where(product => withInactive || product.IsActive);
        var total = await products.CountAsync(cancellationToken);
        if (page.OffsetIn(total) is not { } offset)
        {
            return new PageView<ProductView>([], page.Page, page.Size, total);
        }

        var items = await products.OrderBy(product => product.Name).ThenBy(product => product.Id)
            .Skip(offset).Take(page.Size).ToListAsync(cancellationToken);
        return new PageView<ProductView>([.. items.Select(View)], page.Page, page.Size, total);
    }

    public Task<Result<ProductView>> CreateAsync(string name, decimal price, CancellationToken cancellationToken) =>
        transactions.RunAsync<ProductView>(async (db, ct) =>
        {
            var product = NewProduct(name, price);
            db.Set<Product>().Add(product);
            AuditWriter.Add(db, Entry(AuditKinds.ProductCreated, product, newPrice: product.Price));
            await db.SaveChangesAsync(ct);
            return View(product);
        }, cancellationToken);

    /// <summary>The same price again changes nothing and leaves no second audit entry.</summary>
    public Task<Result<ProductView>> ChangePriceAsync(Guid id, decimal price, CancellationToken cancellationToken) =>
        ChangeAsync(id, product =>
        {
            if (product.Price == price)
            {
                return null;
            }

            var oldPrice = product.Price;
            product.Price = price;
            return Entry(AuditKinds.ProductPriceChanged, product, oldPrice, price);
        }, cancellationToken);

    public Task<Result<ProductView>> SetActiveAsync(Guid id, bool isActive, CancellationToken cancellationToken) =>
        ChangeAsync(id, product =>
        {
            if (product.IsActive == isActive)
            {
                return null;
            }

            product.IsActive = isActive;
            return Entry(isActive ? AuditKinds.ProductReactivated : AuditKinds.ProductDeactivated, product);
        }, cancellationToken);

    /// <summary>The products of the first start (A-007), in the transaction of the setup.</summary>
    public async Task AddSamplesAsync(AppDbContext db, string referenceNumber, CancellationToken cancellationToken)
    {
        foreach (var (name, price) in Samples)
        {
            var product = NewProduct(name, price);
            db.Set<Product>().Add(product);
            AuditWriter.Add(db, new AuditEntry
            {
                At = clock.NowUtc(),
                Kind = AuditKinds.ProductCreated,
                Actor = AuditActors.System,
                ReferenceNumber = referenceNumber,
                ProductId = product.Id,
                NewPrice = price,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Locks the row, then changes it, so two changes at the same moment come one after the other (BR-015). EF Core
    /// writes only the column that was changed. The queue lock comes first, so the change waits only for orders that were
    /// being saved when it asked, and orders that come later wait behind it.
    /// </summary>
    private Task<Result<ProductView>> ChangeAsync(
        Guid id, Func<Product, AuditEntry?> change, CancellationToken cancellationToken) =>
        transactions.RunAsync<ProductView>(async (db, ct) =>
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({QueueLockKey}, {QueueOf(id)})", ct);
            var found = await db.Set<Product>()
                .FromSql($"SELECT id, name, price, is_active, created_at FROM products WHERE id = {id} FOR UPDATE")
                .ToListAsync(ct);
            if (found is not [var product])
            {
                return Refusal.NotFound;
            }

            if (change(product) is { } entry)
            {
                AuditWriter.Add(db, entry);
                await db.SaveChangesAsync(ct);
            }

            return View(product);
        }, cancellationToken);

    /// <summary>The last byte of an ID is random (version 7), and every instance calculates the same number.</summary>
    private static int QueueOf(Guid id) => id.ToByteArray()[15] % QueueLocks;

    private Product NewProduct(string name, decimal price) => new()
    {
        Id = Guid.CreateVersion7(),
        Name = name,
        Price = price,
        IsActive = true,
        CreatedAt = clock.NowUtc(),
    };

    private AuditEntry Entry(string kind, Product product, decimal? oldPrice = null, decimal? newPrice = null) => new()
    {
        At = clock.NowUtc(),
        Kind = kind,
        Actor = AuditActors.Account,
        ReferenceNumber = request.ReferenceNumber,
        AccountId = request.SignedInAccountId,
        ProductId = product.Id,
        OldPrice = oldPrice,
        NewPrice = newPrice,
    };

    private ProductView View(Product product) =>
        new(product.Id, product.Name, product.Price, settings.CurrencyCode, product.IsActive);
}
