using System.Text.Json;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

/// <summary>What the cases of the background job share.</summary>
public abstract class JobTestBase
{
    protected static readonly DateTime TenOClock = TestClock.TenOClock.UtcDateTime;

    protected static DateTime At(int hour, int minute, int second = 0) => TenOClock.Date.Add(new TimeSpan(hour, minute, second));

    /// <summary>A database with all tables, one customer and one product, made by a first start without the timer.</summary>
    protected static async Task<(TestDatabase Database, Guid Customer, Guid Product)> PreparedAsync(DateTime? lastStart = null)
    {
        var database = await TestDatabase.CreateAsync();
        await using (await TestApp.StartAsync(database))
        {
        }

        await SetLastStartAsync(database, lastStart);
        return (database, await database.AddAccountAsync("sample.user"), await database.AddProductAsync());
    }

    protected static Task SetLastStartAsync(TestDatabase database, DateTime? lastStart) =>
        database.ExecuteAsync("UPDATE job_state SET last_started_at = $1", lastStart);

    protected static TestClock ClockAt(DateTime time) => new(new DateTimeOffset(time, TimeSpan.Zero));

    protected static Task<TestApp> StartWithTimerAsync(
        TestDatabase database, DateTime start, string? connectionString = null, params (string Name, string Value)[] settings) =>
        TestApp.StartAsync(database, options =>
        {
            options.WithJobTimer = true;
            options.Clock = ClockAt(start);
            options.ConnectionString = connectionString;
            foreach (var (name, value) in settings)
            {
                options.Settings[name] = value;
            }
        });

    /// <summary>The PENDING order with this number in the order of time, counted from 1.</summary>
    protected static Task<Guid> PendingOrderNumberAsync(TestDatabase database, int number) =>
        database.ScalarAsync<Guid>(
            "SELECT id FROM orders WHERE status = 'PENDING' ORDER BY created_at, id OFFSET $1 LIMIT 1", number - 1);

    protected static async Task AssertStatusesAsync(TestDatabase database, int pending, int processing)
    {
        Assert.Equal(
            (pending, processing),
            ((int)await database.CountAsync("orders", "status = 'PENDING'"), (int)await database.CountAsync("orders", "status = 'PROCESSING'")));
    }

    /// <summary>Exactly this many moves to PROCESSING, and no order is moved twice.</summary>
    protected static async Task AssertEachMovedOnceAsync(TestDatabase database, int orders)
    {
        var entries = await database.AuditAsync("order_status_changed");
        Assert.Equal(orders, entries.Count);
        Assert.Equal(orders, entries.Select(entry => entry["order_id"]).Distinct().Count());
        Assert.All(entries, entry => Assert.Equal(("job", "PENDING", "PROCESSING"), (entry["actor"], entry["old_status"], entry["new_status"])));
    }

    protected static string? Reason(JsonElement entry) => entry.GetProperty("reason").GetString();

    protected static int Moved(JsonElement entry) => entry.GetProperty("movedOrders").GetInt32();

    /// <summary>The next batch of the job takes this long by the clock of the test.</summary>
    protected static void NextBatchTakes(TestApp app, int milliseconds) => app.Faults.BeforeCommand = command =>
    {
        if (command.CommandText.Contains("UPDATE orders", StringComparison.Ordinal))
        {
            app.Faults.BeforeCommand = null;
            app.Clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
        }

        return Task.CompletedTask;
    };

    protected static double DurationMs(JsonElement entry) => entry.GetProperty("durationMs").GetDouble();

    protected static string? Reference(JsonElement entry) => entry.GetProperty("referenceNumber").GetString();
}
