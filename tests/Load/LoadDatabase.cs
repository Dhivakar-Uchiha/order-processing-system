using System.Diagnostics;
using System.Text;
using Npgsql;
using OrderProcessing.Accounts;

namespace OrderProcessing.Tests.Load;

/// <summary>
/// A PostgreSQL in a container of its own, with the same image and the same memory as the delivered one. Unlike the database
/// of the tests it really writes to the disk; without that the result would look better than it is.
/// </summary>
public sealed class LoadDatabase : IAsyncDisposable
{
    public const string Password = "invented-pass-1";
    public const int Customers = 1_000;
    public const int Orders = 100_000;
    private const string Image = "postgres:18.7";

    private readonly string _container;

    private LoadDatabase(string container, string connectionString)
    {
        _container = container;
        ConnectionString = connectionString;
    }

    public string ConnectionString { get; }

    public static async Task<LoadDatabase> StartAsync()
    {
        var secret = Guid.NewGuid().ToString("N");
        var name = $"order-load-{Guid.NewGuid():N}"[..23];
        await DockerAsync(
            "run", "--detach", "--name", name, "--memory", "512m", "--publish", "127.0.0.1::5432",
            "--env", $"POSTGRES_PASSWORD={secret}", "--env", "POSTGRES_DB=order_processing", Image);
        var address = (await DockerAsync("port", name, "5432/tcp")).Split('\n')[0].Trim();
        var database = new LoadDatabase(
            name,
            $"Host=127.0.0.1;Port={address[(address.LastIndexOf(':') + 1)..]};Database=order_processing;Username=postgres;Password={secret}");
        try
        {
            await database.WaitAsync();
            return database;
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }

    /// <summary>Accounts, products and orders in the four statuses after PENDING. Each order has two lines.</summary>
    public async Task FillAsync(int pendingOrders)
    {
        using var hasher = new PasswordHasher();
        var hash = await hasher.HashAsync(Password, CancellationToken.None);
        await ExecuteAsync(
            """
            INSERT INTO accounts (id, user_name, user_name_key, password_hash, role, created_at)
            SELECT uuidv7(), 'customer.' || n, 'customer.' || n, $1, 'Customer', now() FROM generate_series(1, $2) n
            UNION ALL SELECT uuidv7(), 'admin', 'admin', $1, 'Admin', now()
            """,
            hash, Customers);
        await ExecuteAsync(
            "INSERT INTO products (id, name, price, is_active, created_at) SELECT uuidv7(), 'Load product ' || n, 10.00 + n, true, now() FROM generate_series(1, 50) n");
        await AddOrdersAsync(Orders, "(ARRAY['PROCESSING','SHIPPED','DELIVERED','CANCELLED'])[1 + n % 4]", "365 days");
        if (pendingOrders > 0)
        {
            await AddOrdersAsync(pendingOrders, "'PENDING'", "1 hour");
        }

        // The first start has made the tables and has run the job once. The next start shall run it at once.
        await ExecuteAsync("UPDATE job_state SET last_started_at = NULL");
        await ExecuteAsync("VACUUM ANALYZE");
    }

    public async Task<int> ExecuteAsync(string sql, params object[] values)
    {
        await using var connection = await OpenAsync();
        await using var command = CommandFor(connection, sql, values);
        return await command.ExecuteNonQueryAsync();
    }

    /// <summary>The first column of all rows as text.</summary>
    public async Task<List<string>> ReadAsync(string sql, params object[] values)
    {
        await using var connection = await OpenAsync();
        // What a plan shall show is never kept: a batch of the job would change the data.
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = CommandFor(connection, sql, values);
        command.Transaction = transaction;
        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();
        while (await reader.ReadAsync())
        {
            lines.Add(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture) ?? "");
        }

        return lines;
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await DockerAsync("rm", "--force", "--volumes", _container);
    }

    private Task<int> AddOrdersAsync(int count, string status, string period) => ExecuteAsync(
        $"""
         WITH people AS (SELECT id, row_number() OVER (ORDER BY user_name) - 1 AS place FROM accounts WHERE role = 'Customer'),
         goods AS (SELECT id, price, row_number() OVER (ORDER BY price) - 1 AS place FROM products WHERE name LIKE 'Load product %'),
         plan AS (
           SELECT uuidv7() AS id, people.id AS customer_id, {status} AS status, a.id AS first_id, a.price AS first_price,
                  b.id AS second_id, b.price AS second_price, now() - random() * interval '{period}' AS at
           FROM generate_series(1, $1) n
           JOIN people ON people.place = n % {Customers}
           JOIN goods a ON a.place = n % 50 JOIN goods b ON b.place = (n + 7) % 50
         ), new_orders AS (
           INSERT INTO orders (id, customer_id, status, total, created_at, updated_at)
           SELECT id, customer_id, status, first_price + 2 * second_price, at, at FROM plan
         )
         INSERT INTO order_lines (order_id, product_id, position, quantity, unit_price)
         SELECT id, first_id, 1, 1, first_price FROM plan UNION ALL SELECT id, second_id, 2, 2, second_price FROM plan
         """,
        count);

    private async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(ConnectionString + ";Command Timeout=180");
        await connection.OpenAsync();
        return connection;
    }

    private static NpgsqlCommand CommandFor(NpgsqlConnection connection, string sql, object[] values)
    {
        var command = new NpgsqlCommand(sql, connection);
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        return command;
    }

    private async Task WaitAsync()
    {
        // During its first setup the server answers only inside the container, so an open port is not enough.
        var watch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                await ReadAsync("SELECT 1");
                return;
            }
            catch (NpgsqlException) when (watch.Elapsed < TimeSpan.FromSeconds(60))
            {
                await Task.Delay(300);
            }
        }
    }

    private static async Task<string> DockerAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo("docker", arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Docker did not start.");
        var errors = process.StandardError.ReadToEndAsync();
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode == 0
            ? output
            : throw new InvalidOperationException($"docker {arguments[0]} failed: {await errors}");
    }
}
