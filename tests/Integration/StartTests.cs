using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using OrderProcessing.Accounts;
using OrderProcessing.Platform.Database;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

/// <summary>Starts that are refused, and what the first start prepares. Refused starts use the real program.</summary>
public sealed class StartTests
{
    [Theory(Timeout = Limit.Normal)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("inr")]
    [InlineData("XX")]
    [InlineData("ABC")]
    [InlineData("JPY")]
    [InlineData("KWD")]
    public async Task TC_011_Missing_or_wrong_currency(string? currency)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var program = ProgramProcess.Start(database.ConnectionString, ("CurrencyCode", currency));

        Assert.Equal(1, await program.EndedAsync());
        Assert.Contains("CurrencyCode", program.Console, StringComparison.Ordinal);
        Assert.Contains("INR", program.Console, StringComparison.Ordinal);
        Assert.Contains("SGD", program.Console, StringComparison.Ordinal);
        Assert.Equal(0, await NumberOfTablesAsync(database));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_012_Currency_changed_later()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using (var first = await TestApp.StartAsync(database))
        {
            var (customer, _) = await first.CustomerAsync();
            var product = await database.AddProductAsync("Sample product 1", 10.50m);
            (await customer.OrderAsync(null, (product, 2, 10.50m))).IsCreated();
        }

        const string Amounts =
            """
            SELECT (SELECT string_agg(id || ' ' || price, ',' ORDER BY id) FROM products) || ' / '
              || (SELECT string_agg(id || ' ' || total, ',') FROM orders) || ' / '
              || (SELECT string_agg(order_id || ' ' || unit_price, ',') FROM order_lines)
            """;
        var before = await database.ScalarAsync<string>(Amounts);

        await using (var second = ProgramProcess.Start(database.ConnectionString, ("CurrencyCode", "USD")))
        {
            Assert.Equal(1, await second.EndedAsync());
            Assert.Contains("CurrencyCode", second.Console, StringComparison.Ordinal);
            Assert.Contains("INR", second.Console, StringComparison.Ordinal);
            Assert.Contains("USD", second.Console, StringComparison.Ordinal);
        }

        Assert.Equal(before, await database.ScalarAsync<string>(Amounts));
        Assert.Equal("INR", await database.ScalarAsync<string>("SELECT currency_code FROM system_state"));

        await using var third = await TestApp.StartAsync(database, options => options.Settings["CurrencyCode"] = "INR");
        var order = (await (await third.Visitor.SignInAsync("sample.user")).GetAsync("/api/orders")).IsOk().Json.GetProperty("items")[0];
        Assert.Equal((21.00m, "INR"), (order.GetProperty("total").GetDecimal(), order.GetProperty("currency").GetString()));
        Assert.Equal(before, await database.ScalarAsync<string>(Amounts));
    }

    [Theory(Timeout = Limit.Normal)]
    [InlineData("JobIntervalSeconds", "0", "from 1 to 3600")]
    [InlineData("MinimumOrderAgeSeconds", "86401", "from 0 to 86400")]
    [InlineData("MaxOrderLines", "501", "from 1 to 500")]
    [InlineData("RequestsPerMinute", "abc", "from 1 to 10000")]
    [InlineData("SignInFailuresPerUserName", "101", "from 1 to 100")]
    [InlineData("DefaultPageSize", "50", "MaxPageSize", "MaxPageSize", "20")]
    [InlineData("SessionIdleSeconds", "3600", "SessionMaxSeconds", "SessionMaxSeconds", "1800")]
    public async Task TC_045_A_wrong_setting_stops_the_program(
        string name, string value, string named, string? partner = null, string? partnerValue = null)
    {
        await using var database = await TestDatabase.CreateAsync();
        (string, string?)[] settings = partner is null ? [(name, value)] : [(name, value), (partner, partnerValue)];
        await using var program = ProgramProcess.Start(database.ConnectionString, settings);

        await EndedWithoutAPortAsync(program);
        Assert.Contains(name, program.Console, StringComparison.Ordinal);
        Assert.Contains(named, program.Console, StringComparison.Ordinal);
        Assert.Equal(0, await NumberOfTablesAsync(database));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_045_A_wrong_setting_stops_the_program_database()
    {
        await using (var without = ProgramProcess.Start(null, ("ConnectionStrings__Database", null)))
        {
            await EndedWithoutAPortAsync(without);
            Assert.Contains("ConnectionStrings__Database: is missing", without.Console, StringComparison.Ordinal);
        }

        int nobodyListens;
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            nobodyListens = ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        var password = Guid.NewGuid().ToString("N");
        var nowhere = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = nobodyListens,
            Database = "invented",
            Username = "invented",
            Password = password,
        };
        await using var program = ProgramProcess.Start(nowhere.ConnectionString);
        await EndedWithoutAPortAsync(program);
        Assert.Contains("the database cannot be reached (network: ConnectionRefused)", program.Console, StringComparison.Ordinal);
        Assert.DoesNotContain(password, program.Console, StringComparison.Ordinal);
    }

    [Fact(Timeout = Limit.Normal)]
    public Task TC_065_Sample_products() => Task.WhenAll(SamplesOnlyAtTheFirstStartAsync(), FirstStartThatBreaksOffAsync());

    private static async Task SamplesOnlyAtTheFirstStartAsync()
    {
        await using var database = await TestDatabase.CreateAsync();
        Guid deactivated;
        await using (var first = await TestApp.StartAsync(database, Samples))
        {
            var (admin, _) = await first.AdminAsync();
            var items = (await admin.GetAsync("/api/products")).IsOk().Json.GetProperty("items");
            Assert.Equal(5, items.GetArrayLength());
            Assert.All(items.EnumerateArray(), item => Assert.Equal("SGD", item.GetProperty("currency").GetString()));
            deactivated = items[1].GetProperty("id").GetGuid();
            (await admin.DeactivateAsync(deactivated)).IsOk();
            await FiveSamplesAsync(database);
        }

        await using (var second = await TestApp.StartAsync(database, Samples))
        {
            var (admin, _) = await second.AdminAsync();
            var items = (await admin.GetAsync("/api/products")).IsOk().Json.GetProperty("items");
            Assert.Equal(5, items.GetArrayLength());
            var inactive = Assert.Single(items.EnumerateArray(), item => !item.GetProperty("isActive").GetBoolean());
            Assert.Equal(deactivated, inactive.GetProperty("id").GetGuid());
            await FiveSamplesAsync(database);
        }
    }

    /// <summary>The audit entry of the third sample product is refused, so nothing of this start may stay.</summary>
    private static async Task FirstStartThatBreaksOffAsync()
    {
        await using var other = await TestDatabase.CreateAsync();
        await using (var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(other.ConnectionString).Options))
        {
            await db.Database.MigrateAsync();
        }

        await other.RefuseAuditAsync(
            "NEW.kind = 'product_created' AND (SELECT count(*) FROM audit_entries WHERE kind = 'product_created') = 2");
        await using (var broken = ProgramProcess.Start(other.ConnectionString))
        {
            Assert.Equal(1, await broken.EndedAsync());
            Assert.Contains("P0001", broken.Console, StringComparison.Ordinal);
        }

        Assert.Equal(0, await other.CountAsync("system_state"));
        Assert.Equal(0, await other.CountAsync("products"));
        Assert.Equal(0, await other.CountAsync("audit_entries"));

        await other.AllowAuditAsync();
        await using var again = await ProgramProcess.Start(other.ConnectionString).RunningAsync();
        await FiveSamplesAsync(other);
        Assert.Equal(1, await other.CountAsync("system_state"));
    }

    [Theory(Timeout = Limit.Normal)]
    [InlineData(11, false)]
    [InlineData(129, false)]
    [InlineData(11, true)]
    [InlineData(129, true)]
    public async Task TC_116_Secret_that_does_not_fit(int length, bool withAdmin)
    {
        await using var database = await TestDatabase.CreateAsync();
        if (withAdmin)
        {
            await using var first = await TestApp.StartAsync(database, options => options.Settings["AdminPassword"] = "invented-secret-1");
        }

        var before = withAdmin ? await database.QueryAsync("SELECT * FROM accounts") : [];
        Assert.Equal(withAdmin ? 1 : 0, before.Count);

        var secret = "Zq8-mark".PadRight(length, 'w');
        await using var program = ProgramProcess.Start(database.ConnectionString, ("AdminPassword", secret));
        await EndedWithoutAPortAsync(program);
        Assert.Contains("AdminPassword: 12 to 128 characters", program.Console, StringComparison.Ordinal);
        Assert.DoesNotContain("Zq8-mark", program.Console, StringComparison.Ordinal);

        if (withAdmin)
        {
            Assert.Equal(before, await database.QueryAsync("SELECT * FROM accounts"));
        }
        else
        {
            Assert.Equal(0, await NumberOfTablesAsync(database));
        }
    }

    /// <summary>Found by an audit: only the type of an unexpected failure was shown, and nobody could see where it happened.</summary>
    [Fact(Timeout = Limit.Normal)]
    public async Task An_unexpected_failure_names_its_place_and_no_secret()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using (await TestApp.StartAsync(database))
        {
        }

        // The message of this failure repeats the whole row, with the hash of the password.
        await database.ExecuteAsync(
            """
            CREATE FUNCTION repeat_values() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'message-mark %', NEW USING DETAIL = NEW::text; END $$;
            CREATE TRIGGER repeat_values BEFORE INSERT ON accounts FOR EACH ROW EXECUTE FUNCTION repeat_values();
            """);
        await using var program = ProgramProcess.Start(database.ConnectionString, ("AdminPassword", "an invented mark"));
        await EndedWithoutAPortAsync(program);

        foreach (var shown in new[] { "P0001", "DbUpdateException", "Npgsql.PostgresException", $"{nameof(FirstAdmin)}.{nameof(FirstAdmin.CreateIfMissingAsync)}" })
        {
            Assert.Contains(shown, program.Console, StringComparison.Ordinal);
        }

        var password = new NpgsqlConnectionStringBuilder(database.ConnectionString).Password;
        Assert.False(string.IsNullOrEmpty(password));
        foreach (var hidden in new[] { password, "an invented mark", "message-mark", "argon2" })
        {
            Assert.DoesNotContain(hidden, program.Console, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void Samples(TestAppOptions options)
    {
        options.KeepSamples = true;
        options.Settings["CurrencyCode"] = "SGD";
    }

    private static async Task FiveSamplesAsync(TestDatabase database)
    {
        Assert.Equal(5, await database.CountAsync("products"));
        Assert.Equal(5, await database.CountAsync("audit_entries", "kind = 'product_created' AND actor = 'system'"));
        Assert.Equal(5, await database.ScalarAsync<long>(
            "SELECT count(DISTINCT p.id) FROM products p JOIN audit_entries e ON e.product_id = p.id AND e.kind = 'product_created' AND e.new_price = p.price"));
    }

    private static async Task EndedWithoutAPortAsync(ProgramProcess program)
    {
        Assert.Equal(1, await program.EndedAsync());
        Assert.DoesNotContain("listening", program.Console, StringComparison.OrdinalIgnoreCase);
    }

    private static Task<long> NumberOfTablesAsync(TestDatabase database) =>
        database.CountAsync("pg_tables", "schemaname = 'public'");
}
