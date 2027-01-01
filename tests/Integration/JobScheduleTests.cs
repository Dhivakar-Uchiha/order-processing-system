using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OrderProcessing.Platform.Database;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

/// <summary>When the timer starts a run, on one instance.</summary>
public sealed class JobScheduleTests : JobTestBase
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_036_Cancellation_window()
    {
        // Age 0
        await using (var database = await TestDatabase.CreateAsync())
        await using (var app = await TestApp.StartAsync(database, options => options.WithJobTimer = true))
        {
            var timer = new JobTimerDriver(app);
            var product = await database.AddProductAsync();
            var (customer, _) = await app.CustomerAsync();
            await timer.AdvanceSecondsAsync(299);
            var order = (await customer.OrderAsync(null, (product, 1, 10.50m))).IsCreated();
            Assert.Equal(At(10, 4, 59), order.Json.GetProperty("createdAt").GetDateTime());

            await timer.AdvanceSecondsAsync(1);
            Assert.Equal(At(10, 5), await database.LastJobStartAsync());
            await timer.AdvanceSecondsAsync(1);
            var refused = (await customer.CancelAsync(order.Id)).IsRefused(409, "wrong_status");
            Assert.Equal("PROCESSING", refused.Json.GetProperty("currentStatus").GetString());
            Assert.Equal("PROCESSING", await database.StatusOfAsync(order.Id));
        }

        // Age 300
        await using (var database = await TestDatabase.CreateAsync())
        await using (var app = await TestApp.StartAsync(database, options =>
        {
            options.WithJobTimer = true;
            options.Settings["MinimumOrderAgeSeconds"] = "300";
        }))
        {
            var timer = new JobTimerDriver(app);
            var product = await database.AddProductAsync();
            var (customer, _) = await app.CustomerAsync();
            await timer.AdvanceSecondsAsync(60);
            var order = (await customer.OrderAsync(null, (product, 1, 10.50m))).IsCreated();
            Assert.Equal(At(10, 1), order.Json.GetProperty("createdAt").GetDateTime());

            await timer.AdvanceSecondsAsync(240);
            Assert.Equal(At(10, 5), await database.LastJobStartAsync());
            Assert.Equal("PENDING", (await customer.ReadOrderAsync(order.Id)).IsOk().Json.GetProperty("status").GetString());
            await timer.AdvanceSecondsAsync(60);
            Assert.Equal("CANCELLED", (await customer.CancelAsync(order.Id)).IsOk().Json.GetProperty("status").GetString());
            Assert.Equal("CANCELLED", await database.StatusOfAsync(order.Id));
        }
    }

    [Theory(Timeout = Limit.Normal)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TC_040_After_downtime(bool hasRunBefore)
    {
        var (database, customer, product) = await PreparedAsync(hasRunBefore ? At(9, 0) : null);
        await using var _ = database;
        for (var i = 0; i < 4; i++)
        {
            await database.AddOrderAsync(customer, product, createdAt: At(9, 10 + i));
        }

        await using var app = await StartWithTimerAsync(database, TenOClock);
        var timer = new JobTimerDriver(app);
        await timer.SettledAsync();

        Assert.Equal(TenOClock, await database.LastJobStartAsync());
        await AssertStatusesAsync(database, pending: 0, processing: 4);
        await timer.AdvanceSecondsAsync(299);
        Assert.Equal(TenOClock, await database.LastJobStartAsync());
        Assert.Single(app.Log("job_started"));
        Assert.Equal(4, Moved(Assert.Single(app.Log("job_finished"))));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_043_A_run_takes_longer_than_the_interval()
    {
        var (database, customer, product) = await PreparedAsync(At(9, 55));
        await using var _ = database;
        var order = await database.AddOrderAsync(customer, product, createdAt: At(9, 50));
        await using var app = await StartWithTimerAsync(database, At(9, 59, 59));
        var timer = new JobTimerDriver(app);
        await timer.SettledAsync();
        Assert.Equal(At(9, 55), await database.LastJobStartAsync());

        await using (var hold = await Hold.OrderAsync(database, order))
        {
            app.Clock.AdvanceSeconds(1);
            await hold.WaitForAsync(1);
            await timer.AdvanceSecondsAsync(310, withOpenRun: true);

            Assert.Equal(TenOClock, await database.LastJobStartAsync());
            Assert.Single(app.Log("job_started"));
            Assert.Equal("another run works", Reason(Assert.Single(app.Log("job_skipped"))));
            Assert.Empty(app.Log("job_finished", "job_failed"));
        }

        await timer.SettledAsync();
        var finished = Assert.Single(app.Log("job_finished"));
        Assert.Equal((1, 310_000), (Moved(finished), DurationMs(finished)));

        await timer.AdvanceSecondsAsync(289);
        Assert.Equal(TenOClock, await database.LastJobStartAsync());
        await timer.AdvanceSecondsAsync(1);
        Assert.Equal(At(10, 10), await database.LastJobStartAsync());
        Assert.Equal(2, app.Log("job_started").Count);
        Assert.Single(app.Log("job_skipped"));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_046_Short_interval()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database, options =>
        {
            options.WithJobTimer = true;
            options.Settings["JobIntervalSeconds"] = "5";
            options.Settings["MinimumOrderAgeSeconds"] = "0";
        });
        var timer = new JobTimerDriver(app);
        var product = await database.AddProductAsync();
        var (customer, _) = await app.CustomerAsync();
        await timer.AdvanceSecondsAsync(1);
        Assert.Equal(TenOClock, await database.LastJobStartAsync());
        var order = (await customer.OrderAsync(null, (product, 1, 10.50m))).IsCreated().Id;
        Assert.Equal("PENDING", await database.StatusOfAsync(order));

        await timer.AdvanceSecondsAsync(4);

        Assert.Equal(At(10, 0, 5), await database.LastJobStartAsync());
        Assert.Equal("PROCESSING", await database.StatusOfAsync(order));
    }

    [Theory(Timeout = Limit.Normal)]
    [InlineData(7_200, true, 0)]
    [InlineData(7_200, false, 0)]
    [InlineData(100, false, 0)]
    [InlineData(100, false, 1_234_567)] // a real clock shows more digits than the stored start
    public async Task TC_050_The_clock_is_set_back(int secondsBack, bool duringTheRun, int ticks)
    {
        var start = TenOClock.AddTicks(ticks);
        var stored = TenOClock.AddTicks(ticks - (ticks % TimeSpan.TicksPerMillisecond));
        var (database, customer, product) = await PreparedAsync();
        await using var _ = database;
        var order = await database.AddOrderAsync(customer, product, createdAt: At(9, 50));
        var back = TimeSpan.FromSeconds(-secondsBack);
        await using var hold = duringTheRun ? await Hold.OrderAsync(database, order) : null;
        await using var app = await StartWithTimerAsync(database, start);
        var timer = new JobTimerDriver(app);
        if (hold is not null)
        {
            await hold.WaitForAsync(1);
            app.Clock.MoveClockOnly(back);
            await hold.ReleaseAsync();
            await timer.SettledAsync();
        }
        else
        {
            await timer.SettledAsync();
            app.Clock.MoveClockOnly(back);
        }

        Assert.Equal(1, Moved(Assert.Single(app.Log("job_finished"))));
        Assert.Equal("PROCESSING", await database.StatusOfAsync(order));
        Assert.Equal(stored, await database.LastJobStartAsync());

        await timer.AdvanceSecondsAsync(299);
        Assert.Equal(stored, await database.LastJobStartAsync());
        await timer.AdvanceSecondsAsync(1);
        Assert.Equal(stored.AddSeconds(300 - secondsBack), await database.LastJobStartAsync());
        await timer.AdvanceSecondsAsync(299);
        Assert.Equal(stored.AddSeconds(300 - secondsBack), await database.LastJobStartAsync());
        await timer.AdvanceSecondsAsync(1);
        Assert.Equal(stored.AddSeconds(600 - secondsBack), await database.LastJobStartAsync());

        Assert.Equal(3, app.Log("job_started").Count);
        Assert.Empty(app.Log("job_skipped", "job_failed"));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_052_Stored_start_in_the_future()
    {
        var oneDayAhead = TenOClock.AddDays(1);
        var (database, customer, product) = await PreparedAsync(oneDayAhead);
        await using var _ = database;
        var order = await database.AddOrderAsync(customer, product, createdAt: At(9, 50));
        await using var app = await StartWithTimerAsync(database, TenOClock);
        var timer = new JobTimerDriver(app);

        await timer.AdvanceSecondsAsync(299);
        Assert.Equal(oneDayAhead, await database.LastJobStartAsync());
        Assert.Equal("PENDING", await database.StatusOfAsync(order));

        await timer.AdvanceSecondsAsync(1);
        Assert.Equal(At(10, 5), await database.LastJobStartAsync());
        Assert.Equal("PROCESSING", await database.StatusOfAsync(order));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_053_a_Each_claim_is_slow()
    {
        var (database, _, _) = await PreparedAsync();
        await using var __ = database;
        var hold = await HoldJobStateAsync(database);
        await using var app = await StartWithTimerAsync(database, TenOClock);
        var timer = new JobTimerDriver(app);
        for (var run = 0; run < 5; run++)
        {
            if (run > 0)
            {
                // The clock stands 100 ms after the start before.
                hold = await HoldJobStateAsync(database);
                app.Clock.Advance(TimeSpan.FromMilliseconds(299_900));
            }

            await hold.WaitForAsync(1);
            app.Clock.Advance(TimeSpan.FromMilliseconds(100));
            await hold.DisposeAsync();
            await TestApp.UntilAsync(() => app.Log("job_finished").Count == run + 1, "this run has ended");
            await timer.SettledAsync();
            Assert.Equal(TenOClock.AddSeconds(300 * run), await database.LastJobStartAsync());
        }

        Assert.Equal(5, app.Log("job_started").Count);
        Assert.Empty(app.Log("job_skipped", "job_failed"));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_053_c_The_connection_is_slow()
    {
        var (database, _, _) = await PreparedAsync(TenOClock);
        await using var __ = database;
        await using var app = await StartWithTimerAsync(database, TenOClock, settings: ("JobIntervalSeconds", "5"));
        var timer = new JobTimerDriver(app);
        await timer.SettledAsync();
        var gate = HoldNextConnection(app);
        app.Clock.AdvanceSeconds(5);
        await gate.ReachedAsync();
        app.Clock.AdvanceSeconds(7);
        gate.Open();
        await TestApp.UntilAsync(() => app.Log("job_finished", "job_skipped", "job_failed").Count == 1, "the attempt has ended");
        await timer.SettledAsync();
        Assert.Equal(At(10, 0, 12), await database.LastJobStartAsync());
        // With a start time of 5 a second run would follow at once, and its stored start would be 12 as well.
        Assert.Single(app.Log("job_started"));

        await timer.AdvanceAsync(TimeSpan.FromMilliseconds(4_999));
        Assert.Equal(At(10, 0, 12), await database.LastJobStartAsync());
        await timer.AdvanceAsync(TimeSpan.FromMilliseconds(1));
        Assert.Equal(At(10, 0, 17), await database.LastJobStartAsync());
        Assert.Equal(2, app.Log("job_started").Count);
        Assert.Empty(app.Log("job_skipped", "job_failed"));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_053_d_No_database_when_a_run_is_due()
    {
        var (database, customerId, product) = await PreparedAsync(TenOClock);
        await using var _ = database;
        var order = await database.AddOrderAsync(customerId, product, createdAt: TenOClock);
        await using var relay = new TcpRelay(database);
        await using var app = await StartWithTimerAsync(database, TenOClock, relay.ConnectionString);
        var timer = new JobTimerDriver(app);
        var customer = await app.Visitor.SignInAsync("sample.user");
        await timer.AdvanceSecondsAsync(299);
        Assert.Equal(TenOClock, await database.LastJobStartAsync());

        relay.Close();
        await timer.AdvanceSecondsAsync(1);
        (await customer.GetAsync("/api/orders")).IsRefused(503, "database_not_available");
        var failed = Assert.Single(app.Log("job_failed"));
        Assert.Equal(("database_not_available", 0), (Reason(failed), Moved(failed)));
        relay.Open();

        await timer.AdvanceSecondsAsync(59);
        Assert.Equal(TenOClock, await database.LastJobStartAsync());
        Assert.Equal("PENDING", await database.StatusOfAsync(order));
        await timer.AdvanceSecondsAsync(1);
        Assert.Equal(At(10, 6), await database.LastJobStartAsync());
        Assert.Equal("PROCESSING", await database.StatusOfAsync(order));

        await timer.AdvanceSecondsAsync(299);
        Assert.Equal(At(10, 6), await database.LastJobStartAsync());
        await timer.AdvanceSecondsAsync(1);
        Assert.Equal(At(10, 11), await database.LastJobStartAsync());
        Assert.Single(app.Log("job_failed"));
        Assert.Empty(app.Log("job_skipped"));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_053_e_The_first_look_at_the_stored_start_fails()
    {
        var (database, customerId, product) = await PreparedAsync();
        await using var _ = database;
        var order = await database.AddOrderAsync(customerId, product, createdAt: TenOClock);
        var looks = 0;
        // Registered here, because the timer looks before the test could reach the application.
        var faults = new Faults
        {
            BeforeCommand = command => command.CommandText.Contains("FROM job_state", StringComparison.Ordinal) && Interlocked.Increment(ref looks) == 1
                ? throw Faults.Postgres("57P01")
                : Task.CompletedTask,
        };
        await using var app = await TestApp.StartAsync(database, options =>
        {
            options.WithJobTimer = true;
            options.Services = services => services.ConfigureDbContext<AppDbContext>(db => db.AddInterceptors(faults));
        });
        var timer = new JobTimerDriver(app);
        await TestApp.UntilAsync(() => app.Log("job_failed").Count == 1, "the first look has failed");
        await timer.SettledAsync();
        Assert.Equal("PENDING", await database.StatusOfAsync(order));

        await timer.AdvanceSecondsAsync(59);
        Assert.Empty(app.Log("job_started"));
        await timer.AdvanceSecondsAsync(1);
        Assert.Single(app.Log("job_finished"));
        Assert.Equal("PROCESSING", await database.StatusOfAsync(order));
        Assert.Equal(At(10, 1), await database.LastJobStartAsync());
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_054_Normal_stop_during_a_run()
    {
        var (database, customer, product) = await PreparedAsync();
        await using var _ = database;
        await database.AddManyOrdersAsync(customer, product, 2_500, TenOClock);
        await using (var hold = await Hold.OrderAsync(database, await PendingOrderNumberAsync(database, 1_500)))
        await using (var app = await StartWithTimerAsync(database, TenOClock))
        {
            await hold.WaitForAsync(1);
            await AssertStatusesAsync(database, pending: 1_500, processing: 1_000);
            var stop = app.StopAsync();
            await Task.Delay(TimeSpan.FromSeconds(1));
            Assert.False(stop.IsCompleted, "The application has stopped without waiting for the open batch.");

            await hold.ReleaseAsync();
            await stop.WaitAsync(TimeSpan.FromSeconds(20));
            await AssertStatusesAsync(database, pending: 500, processing: 2_000);
            var failed = Assert.Single(app.Log("job_failed"));
            Assert.Equal(("application stops", 2_000), (Reason(failed), Moved(failed)));
            Assert.Empty(app.Log("job_finished"));
        }

        await using var again = await StartWithTimerAsync(database, At(10, 5));
        await new JobTimerDriver(again).SettledAsync();
        Assert.Equal(At(10, 5), await database.LastJobStartAsync());
        Assert.Equal(500, Moved(Assert.Single(again.Log("job_finished"))));
        await AssertStatusesAsync(database, pending: 0, processing: 2_500);
        await AssertEachMovedOnceAsync(database, 2_500);
    }

    /// <summary>The claim of a run has to wait for this row.</summary>
    private static Task<Hold> HoldJobStateAsync(TestDatabase database) =>
        Hold.TakeAsync(database, "SELECT 1 FROM job_state WHERE name = 'pending-orders' FOR UPDATE");

    internal static Gate HoldNextConnection(TestApp app)
    {
        var gate = new Gate();
        var isFirst = 1;
        app.Faults.BeforeOpen = _ => Interlocked.Exchange(ref isFirst, 0) == 1 ? gate.StopHereAsync() : Task.CompletedTask;
        return gate;
    }
}
