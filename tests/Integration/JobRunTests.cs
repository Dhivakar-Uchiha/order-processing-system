using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

/// <summary>Runs that the test starts itself. The timer is off.</summary>
public sealed class JobRunTests : JobTestBase
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_034_Cancellation_and_job_on_one_order()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync();
        var (customer, customerId) = await app.CustomerAsync();

        // 1: the cancellation has changed the row and stands before its commit, the job waits for it.
        var first = await database.AddOrderAsync(customerId, product);
        var (stop, holder) = HoldNextCommit(app);
        var cancellation = customer.CancelAsync(first);
        await stop.ReachedAsync();
        var run = app.RunJobAsync();
        await Hold.WaitUntilBlockedAsync(database, holder(), waiting: 1);
        stop.Open();

        var cancelled = (await cancellation).IsOk();
        Assert.Equal("CANCELLED", cancelled.Json.GetProperty("status").GetString());
        Assert.Equal(0, await run);
        Assert.Equal("CANCELLED", await database.StatusOfAsync(first));
        var entry = Assert.Single(await database.AuditAsync("order_status_changed"));
        Assert.Equal((first, "account", "PENDING", "CANCELLED"), (entry["order_id"], entry["actor"], entry["old_status"], entry["new_status"]));

        // 2: the other way round.
        app.Clock.AdvanceSeconds(300);
        customer = await app.Visitor.SignInAsync("sample.user");
        var second = await database.AddOrderAsync(customerId, product);
        (stop, holder) = HoldNextCommit(app);
        run = app.RunJobAsync();
        await stop.ReachedAsync();
        cancellation = customer.CancelAsync(second);
        await Hold.WaitUntilBlockedAsync(database, holder(), waiting: 1);
        stop.Open();

        var refused = (await cancellation).IsRefused(409, "wrong_status");
        Assert.Equal("PROCESSING", refused.Json.GetProperty("currentStatus").GetString());
        Assert.Equal(1, await run);
        Assert.Equal("PROCESSING", await database.StatusOfAsync(second));
        Assert.Equal("CANCELLED", await database.StatusOfAsync(first));
        entry = Assert.Single((await database.AuditAsync("order_status_changed")).Skip(1));
        Assert.Equal((second, "job", "PENDING", "PROCESSING"), (entry["order_id"], entry["actor"], entry["old_status"], entry["new_status"]));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_035_CANCELLED_stays()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync();
        var customer = await database.AddAccountAsync("sample.user");
        var cancelled = await database.AddOrderAsync(customer, product, "CANCELLED", At(9, 0), At(9, 1));

        for (var run = 0; run < 3; run++)
        {
            var pending = await database.AddOrderAsync(customer, product, createdAt: app.Clock.UtcNow);
            Assert.Equal(1, await app.RunJobAsync());
            Assert.Equal("PROCESSING", await database.StatusOfAsync(pending));
            var stored = Assert.Single(await database.QueryAsync("SELECT status, updated_at FROM orders WHERE id = $1", cancelled));
            Assert.Equal(("CANCELLED", At(9, 1)), (stored["status"], stored["updated_at"]));
            app.Clock.AdvanceSeconds(300);
        }

        await AssertEachMovedOnceAsync(database, 3);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_037_A_run_moves_only_PENDING_orders()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database, options => options.Settings["MinimumOrderAgeSeconds"] = "0");
        var product = await database.AddProductAsync();
        var customer = await database.AddAccountAsync("sample.user");
        Guid[] pending =
        [
            await database.AddOrderAsync(customer, product, createdAt: At(9, 0)),
            await database.AddOrderAsync(customer, product, createdAt: At(9, 30)),
            await database.AddOrderAsync(customer, product, createdAt: At(9, 59, 50)),
        ];
        var cancelled = await database.AddOrderAsync(customer, product, "CANCELLED", At(9, 10), At(9, 11));
        var shipped = await database.AddOrderAsync(customer, product, "SHIPPED", At(9, 20), At(9, 21));

        Assert.Equal(3, await app.RunJobAsync());
        await AssertOrdersAsync();

        app.Clock.AdvanceSeconds(300);
        Assert.Equal(0, await app.RunJobAsync());
        await AssertOrdersAsync();

        async Task AssertOrdersAsync()
        {
            var orders = (await database.QueryAsync("SELECT id, status, created_at, updated_at FROM orders"))
                .ToDictionary(row => (Guid)row["id"]!, row => (row["status"], row["created_at"], row["updated_at"]));
            Assert.Equal(("PROCESSING", At(9, 0), TenOClock), orders[pending[0]]);
            Assert.Equal(("PROCESSING", At(9, 30), TenOClock), orders[pending[1]]);
            Assert.Equal(("PROCESSING", At(9, 59, 50), TenOClock), orders[pending[2]]);
            Assert.Equal(("CANCELLED", At(9, 10), At(9, 11)), orders[cancelled]);
            Assert.Equal(("SHIPPED", At(9, 20), At(9, 21)), orders[shipped]);
        }
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_038_Exactly_the_minimum_age()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database, options => options.Settings["MinimumOrderAgeSeconds"] = "300");
        var product = await database.AddProductAsync();
        var customer = await database.AddAccountAsync("sample.user");
        var tooYoung = await database.AddOrderAsync(customer, product, createdAt: At(9, 55, 1));
        var oldEnough = await database.AddOrderAsync(customer, product, createdAt: At(9, 55, 0));

        Assert.Equal(1, await app.RunJobAsync());

        Assert.Equal("PENDING", await database.StatusOfAsync(tooYoung));
        Assert.Equal("PROCESSING", await database.StatusOfAsync(oldEnough));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_041_A_run_fails_in_the_middle()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var first = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync();
        var (customer, customerId) = await first.CustomerAsync();
        await database.AddManyOrdersAsync(customerId, product, 2_500, TenOClock);
        await database.RefuseAuditAsync($"NEW.order_id = '{await PendingOrderNumberAsync(database, 2_500)}'");

        NextBatchTakes(first, 1_250);
        Assert.Equal(2_000, await first.RunJobAsync());

        // Before any other request: a connection that went back to the pool would still hold the lock.
        await TestApp.UntilAsync(async () => await database.AdvisoryLocksAsync() == 0, "the lock of the job is free", seconds: 5);
        await AssertStatusesAsync(database, pending: 500, processing: 2_000);
        var failed = Assert.Single(first.Log("job_failed"));
        Assert.Equal("unexpected_failure", Reason(failed));
        Assert.Equal(1_250, DurationMs(failed));
        Assert.Equal(2_000, Moved(failed));
        Assert.Empty(first.Log("job_finished"));
        (await customer.GetAsync("/api/orders")).IsOk();

        await database.AllowAuditAsync();
        await using var second = await TestApp.StartAsync(database, options => options.Clock = ClockAt(At(10, 5)));
        Assert.Equal(500, await second.RunJobAsync());
        await AssertStatusesAsync(database, pending: 0, processing: 2_500);
        await AssertEachMovedOnceAsync(database, 2_500);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_049_Log_of_a_run()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync();
        var customer = await database.AddAccountAsync("sample.user");
        for (var i = 0; i < 3; i++)
        {
            await database.AddOrderAsync(customer, product);
        }

        NextBatchTakes(app, 1_250);
        await app.RunJobAsync();
        app.Clock.AdvanceSeconds(300);
        NextBatchTakes(app, 340);
        await app.RunJobAsync();

        var entries = app.Log("job_started", "job_finished", "job_skipped", "job_failed");
        Assert.Equal(["job_started", "job_finished", "job_started", "job_finished"], entries.Select(entry => entry.GetProperty("event").GetString()));
        Assert.Equal(Reference(entries[0]), Reference(entries[1]));
        Assert.Equal(Reference(entries[2]), Reference(entries[3]));
        Assert.NotEqual(Reference(entries[0]), Reference(entries[2]));
        Assert.Equal((3, 0), (Moved(entries[1]), Moved(entries[3])));
        Assert.Equal((1_250, 340), (DurationMs(entries[1]), DurationMs(entries[3])));

        var audit = await database.AuditAsync();
        Assert.Equal(3, audit.Count);
        Assert.All(audit, entry => Assert.Equal(Reference(entries[0]), entry["reference_number"]));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_055_More_than_one_batch_and_orders_that_arrive_during_the_run()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync();
        var customerId = await database.AddAccountAsync("sample.user");

        await database.AddManyOrdersAsync(customerId, product, 1_000, app.Clock.UtcNow);
        Assert.Equal(1_000, await app.RunJobAsync());
        await AssertStatusesAsync(database, pending: 0, processing: 1_000);

        app.Clock.AdvanceSeconds(300);
        await database.AddManyOrdersAsync(customerId, product, 1_001, app.Clock.UtcNow);
        Assert.Equal(1_001, await app.RunJobAsync());
        await AssertStatusesAsync(database, pending: 0, processing: 2_001);

        app.Clock.AdvanceSeconds(300);
        var customer = await app.Visitor.SignInAsync("sample.user");
        await database.AddManyOrdersAsync(customerId, product, 2_500, app.Clock.UtcNow);
        var arrived = new List<Guid>();
        Task<int> run;
        await using (var hold = await Hold.OrderAsync(database, await PendingOrderNumberAsync(database, 1_500)))
        {
            run = app.RunJobAsync();
            await hold.WaitForAsync(1);
            await AssertStatusesAsync(database, pending: 1_500, processing: 3_001);
            app.Clock.AdvanceSeconds(1);
            for (var i = 0; i < 3; i++)
            {
                arrived.Add((await customer.OrderAsync(null, (product, 1, 10.50m))).IsCreated().Id);
            }
        }

        Assert.Equal(2_500, await run);
        await AssertStatusesAsync(database, pending: 3, processing: 4_501);
        foreach (var order in arrived)
        {
            Assert.Equal("PENDING", await database.StatusOfAsync(order));
        }

        await AssertEachMovedOnceAsync(database, 4_501);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_062_An_order_until_DELIVERED_as_the_customer_sees_it_with_a_deactivated_product()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync("Sample product 1", 10.50m);
        var (customer, _) = await app.CustomerAsync();
        var (admin, _) = await app.AdminAsync();

        var placed = (await customer.OrderAsync(null, (product, 2, 10.50m))).IsCreated();
        (await admin.DeactivateAsync(product)).IsOk();
        await AssertSeenAsync("PENDING", minute: 0);

        app.Clock.AdvanceTo(10, 1, 0);
        Assert.Equal(1, await app.RunJobAsync());
        await AssertSeenAsync("PROCESSING", minute: 1);

        app.Clock.AdvanceTo(10, 2, 0);
        (await admin.SetStatusAsync(placed.Id, "SHIPPED")).IsOk();
        await AssertSeenAsync("SHIPPED", minute: 2);

        app.Clock.AdvanceTo(10, 3, 0);
        (await admin.SetStatusAsync(placed.Id, "DELIVERED")).IsOk();
        await AssertSeenAsync("DELIVERED", minute: 3);

        async Task AssertSeenAsync(string status, int minute)
        {
            var order = (await customer.ReadOrderAsync(placed.Id)).IsOk().Json;
            var listed = Assert.Single((await customer.GetAsync("/api/orders")).IsOk().Json.GetProperty("items").EnumerateArray());
            foreach (var seen in new[] { order, listed })
            {
                Assert.Equal(placed.Id, seen.GetProperty("id").GetGuid());
                Assert.Equal(status, seen.GetProperty("status").GetString());
                Assert.Equal(TenOClock, seen.GetProperty("createdAt").GetDateTime());
                Assert.Equal(At(10, minute), seen.GetProperty("updatedAt").GetDateTime());
            }

            var line = Assert.Single(order.GetProperty("lines").EnumerateArray());
            Assert.Equal(
                (product, "Sample product 1", 2, 10.50m, 21.00m),
                (line.GetProperty("productId").GetGuid(), line.GetProperty("productName").GetString(), line.GetProperty("quantity").GetInt32(),
                    line.GetProperty("unitPrice").GetDecimal(), line.GetProperty("lineTotal").GetDecimal()));
        }
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_112_Order_of_an_ended_session()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync();
        var (customer, _) = await app.CustomerAsync();
        var order = (await customer.OrderAsync(null, (product, 1, 10.50m))).IsCreated().Id;

        app.Clock.AdvanceSeconds(301);
        (await customer.ReadOrderAsync(order)).IsRefused(401, "not_signed_in");

        Assert.Equal(1, await app.RunJobAsync());
        Assert.Equal("PROCESSING", await database.StatusOfAsync(order));
    }

    /// <summary>The next commit of the application stops until the gate is opened. Later ones do not.</summary>
    private static (Gate Gate, Func<int> ProcessId) HoldNextCommit(TestApp app)
    {
        var gate = new Gate();
        var processId = 0;
        app.Faults.BeforeCommit = connection =>
        {
            if (Interlocked.CompareExchange(ref processId, ((Npgsql.NpgsqlConnection)connection).ProcessID, 0) != 0)
            {
                return Task.CompletedTask;
            }

            return gate.StopHereAsync();
        };
        return (gate, () => processId);
    }
}
