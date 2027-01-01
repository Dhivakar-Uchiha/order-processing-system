using System.Collections.Concurrent;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class FailureTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_097_Unexpected_failure()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var (customer, _) = await app.CustomerAsync();

        app.Faults.BeforeCommand = command => command.CommandText.Contains("FROM products", StringComparison.Ordinal)
            ? throw Faults.Postgres("XX000", "a text with the mark Qx7vB2")
            : Task.CompletedTask;
        var answer = (await customer.GetAsync("/api/products")).IsRefused(500, "unexpected_failure");
        foreach (var hidden in new[] { "Qx7vB2", "Exception", "Npgsql", "OrderProcessing", "   at ", ".cs", "XX000" })
        {
            Assert.DoesNotContain(hidden, answer.Text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(["type", "title", "status", "code", "referenceNumber"], Answer.FieldsOf(answer.Json));
        await TestApp.UntilAsync(() => app.Log("request_failed").Count > 0, "the failure is in the system log");
        var entry = Assert.Single(app.Log("request_failed"));
        Assert.Equal(answer.ReferenceNumber, entry.GetProperty("referenceNumber").GetString());
        Assert.Equal(500, entry.GetProperty("status").GetInt32());
        Assert.Contains(entry.GetProperty("failure").EnumerateArray(), part => part.GetProperty("type").GetString() == "Npgsql.PostgresException");

        app.Faults.BeforeCommand = null;
        (await customer.GetAsync("/api/products")).IsOk();
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_098_The_database_is_away()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var relay = new TcpRelay(database);
        await using var app = await TestApp.StartAsync(database, options =>
        {
            options.ConnectionString = relay.ConnectionString;
            options.Settings["RequestsPerMinute"] = "2";
        });
        var (customer, _) = await app.CustomerAsync();

        relay.Close();
        for (var request = 0; request < 3; request++)
        {
            (await customer.GetAsync("/api/products")).IsRefused(503, "database_not_available");
        }

        relay.Open();
        app.Faults.BeforeCommand = command => command.CommandText.Contains("UPDATE sessions", StringComparison.Ordinal)
            ? throw Faults.Postgres("XX000")
            : Task.CompletedTask;
        for (var request = 0; request < 3; request++)
        {
            (await customer.GetAsync("/api/products")).IsRefused(500, "unexpected_failure");
        }

        app.Faults.BeforeCommand = null;
        (await customer.GetAsync("/api/products")).IsOk();
        (await customer.GetAsync("/api/products")).IsOk();
        (await customer.GetAsync("/api/products")).IsRefused(429, "too_many_requests");
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_129_SQL_inside_a_value_is_only_text()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync();
        var (first, _) = await app.CustomerAsync();
        var (second, _) = await app.CustomerAsync("second.user");
        var (admin, _) = await app.AdminAsync();
        var tables = await TablesAsync(database);
        Assert.Contains("orders", tables);
        var sessions = await database.CountAsync("sessions");

        // The rules for the input stop a quote at the sign-in before the query. So the text of every statement is looked at too:
        // no value of a caller may stand in it, harmless or not.
        var statements = new ConcurrentQueue<string>();
        app.Faults.BeforeCommand = command =>
        {
            statements.Enqueue(command.CommandText);
            return Task.CompletedTask;
        };

        const string Name = "x'); DROP TABLE orders; --";
        (await admin.PostAsync("/api/products", new { name = Name, price = 1.00m })).IsCreated();
        Assert.Contains(
            (await first.GetAsync("/api/products")).IsOk().Json.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("name").GetString() == Name);

        const string Key = "' OR '1'='1";
        var ofFirst = (await first.OrderAsync(Key, (product, 1, 10.50m))).IsCreated();
        var ofSecond = (await second.OrderAsync(Key, (product, 1, 10.50m))).IsCreated();
        Assert.NotEqual(ofFirst.Id, ofSecond.Id);
        Assert.Equal(ofFirst.Id, (await first.OrderAsync(Key, (product, 1, 10.50m))).IsOk().Id);

        (await first.GetAsync("/api/orders?status=" + Uri.EscapeDataString("PENDING' OR '1'='1"))).IsInvalid("status");
        (await app.Visitor.SignUpAsync("a' OR '1'='1")).IsInvalid("userName");
        (await app.Visitor.TrySignInAsync("a' OR '1'='1")).IsRefused(401, "sign_in_failed");
        (await app.Visitor.TrySignInAsync("sample.user' --")).IsRefused(401, "sign_in_failed");
        (await app.Visitor.TrySignInAsync("sample.user", "' OR '1'='1")).IsRefused(401, "sign_in_failed");
        (await app.Visitor.TrySignInAsync("harmless.name")).IsRefused(401, "sign_in_failed");

        Assert.Contains(statements, statement => statement.Contains("FROM accounts", StringComparison.Ordinal));
        foreach (var value in new[] { "DROP TABLE", "'1'='1", "sample.user", "harmless.name" })
        {
            Assert.DoesNotContain(statements, statement => statement.Contains(value, StringComparison.OrdinalIgnoreCase));
        }

        Assert.Equal(sessions, await database.CountAsync("sessions"));
        Assert.Equal(tables, await TablesAsync(database));
        Assert.Equal((2, 2, 3), (await database.CountAsync("orders"), await database.CountAsync("products"), await database.CountAsync("accounts")));
    }

    private static async Task<string[]> TablesAsync(TestDatabase database) =>
        await database.ScalarAsync<string[]>("SELECT array_agg(tablename::text ORDER BY tablename) FROM pg_tables WHERE schemaname = 'public'");
}
