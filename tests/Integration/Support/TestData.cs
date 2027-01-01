using OrderProcessing.Accounts;

namespace OrderProcessing.Tests.Integration.Support;

/// <summary>Writes invented records directly into the database, for what the functions cannot or should not create.</summary>
public static class TestData
{
    public const string Password = "invented-pass-1";

    // The hash of the one password of all accounts that are written directly. Made once, because it is slow on purpose.
    private static readonly Lazy<Task<string>> PasswordHash = new(async () =>
    {
        using var hasher = new PasswordHasher();
        return await hasher.HashAsync(Password, CancellationToken.None);
    });

    public static async Task<Guid> AddAccountAsync(this TestDatabase database, string userName, string role = "Customer")
    {
        var id = Guid.CreateVersion7();
        await database.ExecuteAsync(
            "INSERT INTO accounts (id, user_name, user_name_key, password_hash, role, created_at) VALUES ($1, $2, lower($2), $3, $4, $5)",
            id, userName, await PasswordHash.Value, role, TestClock.TenOClock.UtcDateTime);
        return id;
    }

    public static async Task<Guid> AddProductAsync(
        this TestDatabase database, string name = "Sample product 1", decimal price = 10.50m, bool isActive = true, Guid? id = null)
    {
        var productId = id ?? Guid.CreateVersion7();
        await database.ExecuteAsync(
            "INSERT INTO products (id, name, price, is_active, created_at) VALUES ($1, $2, $3, $4, $5)",
            productId, name, price, isActive, TestClock.TenOClock.UtcDateTime);
        return productId;
    }

    /// <summary>An order with one line of quantity 1, in any status and with any time.</summary>
    public static async Task<Guid> AddOrderAsync(
        this TestDatabase database, Guid customer, Guid product, string status = "PENDING", DateTime? createdAt = null,
        DateTime? updatedAt = null, Guid? id = null, decimal price = 10.50m)
    {
        var orderId = id ?? Guid.CreateVersion7();
        var created = createdAt ?? TestClock.TenOClock.UtcDateTime;
        await database.ExecuteAsync(
            """
            WITH new_order AS (
              INSERT INTO orders (id, customer_id, status, total, created_at, updated_at) VALUES ($1, $2, $3, $4, $5, $6)
            )
            INSERT INTO order_lines (order_id, product_id, position, quantity, unit_price) VALUES ($1, $7, 1, 1, $4)
            """,
            orderId, customer, status, price, created, updatedAt ?? created, product);
        return orderId;
    }

    /// <summary>Many PENDING orders, each one a millisecond younger than the one before. The last one is as old as given.</summary>
    public static Task AddManyOrdersAsync(
        this TestDatabase database, Guid customer, Guid product, int count, DateTime youngest, string status = "PENDING") =>
        database.ExecuteAsync(
            """
            WITH new_orders AS (
              INSERT INTO orders (id, customer_id, status, total, created_at, updated_at)
              SELECT gen_random_uuid(), $1, $3, 10.50, t, t
              FROM generate_series(1, $4) n, LATERAL (SELECT $5::timestamptz - ($4 - n) * interval '1 millisecond' AS t) times
              RETURNING id
            )
            INSERT INTO order_lines (order_id, product_id, position, quantity, unit_price)
            SELECT id, $2, 1, 1, 10.50 FROM new_orders
            """,
            customer, product, status, count, youngest);

    public static Task<string> StatusOfAsync(this TestDatabase database, Guid order) =>
        database.ScalarAsync<string>("SELECT status FROM orders WHERE id = $1", order);

    /// <summary>The audit entries in the order in which they were written, without those of the setup.</summary>
    public static Task<List<Dictionary<string, object?>>> AuditAsync(this TestDatabase database, params string[] kinds) =>
        kinds.Length == 0
            ? database.QueryAsync("SELECT * FROM audit_entries WHERE actor <> 'system' ORDER BY id")
            : database.QueryAsync("SELECT * FROM audit_entries WHERE actor <> 'system' AND kind = ANY($1) ORDER BY id", [kinds]);

    /// <summary>From now on the database refuses audit entries, until <see cref="AllowAuditAsync"/>.</summary>
    /// <param name="condition">Which new entries are refused, for example NEW.order_id = '...'.</param>
    public static Task RefuseAuditAsync(this TestDatabase database, string condition = "true") =>
        database.ExecuteAsync(
            $"""
             CREATE FUNCTION refuse_audit() RETURNS trigger LANGUAGE plpgsql AS $$
             BEGIN
               IF {condition} THEN RAISE EXCEPTION 'refused by a test'; END IF;
               RETURN NEW;
             END $$;
             CREATE TRIGGER refuse_audit BEFORE INSERT ON audit_entries FOR EACH ROW EXECUTE FUNCTION refuse_audit();
             """);

    public static Task AllowAuditAsync(this TestDatabase database) =>
        database.ExecuteAsync("DROP TRIGGER refuse_audit ON audit_entries; DROP FUNCTION refuse_audit()");

    /// <summary>How many advisory locks are held or wanted in this database: the lock of the job is one.</summary>
    public static Task<long> AdvisoryLocksAsync(this TestDatabase database) =>
        database.ScalarAsync<long>(
            "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND database = (SELECT oid FROM pg_database WHERE datname = current_database())");

    public static Task<DateTime?> LastJobStartAsync(this TestDatabase database) =>
        database.ScalarAsync<DateTime?>("SELECT last_started_at FROM job_state WHERE name = 'pending-orders'");
}
