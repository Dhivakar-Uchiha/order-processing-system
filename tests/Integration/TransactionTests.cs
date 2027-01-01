using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class TransactionTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_069_Deadlock_again_and_again()
    {
        await using var scene = await OrderScene.StartAsync();
        var (database, faults) = (scene.Database, scene.App.Faults);
        var line = (scene.P1, 1, 10.50m);
        var attempts = 0;

        void DeadlockAt(string statement, int times)
        {
            attempts = 0;
            faults.BeforeCommand = async command =>
            {
                if (command.CommandText.Contains(statement, StringComparison.Ordinal))
                {
                    attempts++;
                    if (attempts <= times)
                    {
                        await Faults.DeadlockAsync(command);
                    }
                }
            };
        }

        // a) Each attempt to save an order.
        DeadlockAt("INSERT INTO orders", int.MaxValue);
        Assert.Equal(1, (await scene.Customer.OrderAsync(null, line)).IsRefused(503, "try_again").RetryAfter);
        Assert.Equal(4, attempts);
        await scene.HasOrdersAsync(0, 0);

        // b) Only the first three attempts to save it.
        DeadlockAt("INSERT INTO orders", 3);
        var order = (await scene.Customer.OrderAsync(null, line)).IsCreated();
        Assert.Equal(4, attempts);
        await scene.HasOrdersAsync(1, 1);

        // c) The first three attempts to lock its products.
        DeadlockAt("FOR SHARE", 3);
        (await scene.Customer.OrderAsync(null, line)).IsCreated();
        Assert.Equal(4, attempts);
        await scene.HasOrdersAsync(2, 2);

        // d) Cancel.
        DeadlockAt("UPDATE orders", 3);
        Assert.Equal("CANCELLED", OrderScene.StatusOf((await scene.Customer.CancelAsync(order.Id)).IsOk()));
        Assert.Equal(4, attempts);
        Assert.Equal("CANCELLED", await database.StatusOfAsync(order.Id));
        Assert.Single(await database.AuditAsync("order_status_changed"));

        // e) Change a price.
        DeadlockAt("UPDATE products", 3);
        (await scene.Admin.SetPriceAsync(scene.P1, 12.00m)).IsOk();
        Assert.Equal(4, attempts);
        Assert.Equal(12.00m, await database.ScalarAsync<decimal>("SELECT price FROM products WHERE id = $1", scene.P1));
        Assert.Single(await database.AuditAsync("product_price_changed"));

        // f) A batch of the job, after its audit entries were prepared. No entry of a failed attempt may be left.
        await database.AddOrderAsync(scene.CustomerId, scene.P1);
        DeadlockAt("INSERT INTO audit_entries", 3);
        Assert.Equal(2, await scene.App.RunJobAsync());
        Assert.Equal(4, attempts);
        var moved = (await database.QueryAsync("SELECT id FROM orders WHERE status = 'PROCESSING'")).Select(row => (Guid)row["id"]!);
        var entries = await database.AuditAsync("order_status_changed");
        Assert.Equal(moved.Order(), entries.Select(entry => (Guid)entry["order_id"]!).Where(id => id != order.Id).Order());
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_071_Failure_while_an_order_is_saved()
    {
        await using var scene = await OrderScene.StartAsync();
        await scene.Database.ExecuteAsync(
            """
            CREATE FUNCTION refuse_line() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              IF NEW.position = 2 THEN RAISE EXCEPTION 'refused by a test'; END IF;
              RETURN NEW;
            END $$;
            CREATE TRIGGER refuse_line BEFORE INSERT ON order_lines FOR EACH ROW EXECUTE FUNCTION refuse_line();
            """);
        Task<Answer> SendAsync() => scene.Customer.OrderAsync("K1", (scene.P1, 1, 10.50m), (scene.P2, 1, 3.20m));

        var failed = (await SendAsync()).IsRefused(500, "unexpected_failure");
        Assert.DoesNotContain("refused by a test", failed.Text, StringComparison.Ordinal);
        await scene.HasOrdersAsync(0, 0);

        await scene.Database.ExecuteAsync("DROP TRIGGER refuse_line ON order_lines");
        (await SendAsync()).IsCreated();
        await scene.HasOrdersAsync(1, 2);
    }
}

public sealed class TransactionCommitTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_131_The_commit_gets_no_answer()
    {
        var database = await TestDatabase.CreateAsync();
        await using var relay = new TcpRelay(database);
        await using var scene = await OrderScene.StartAsync(
            configure: options => options.ConnectionString = relay.ConnectionString, database: database);
        var line = (scene.P1, 1, 10.50m);

        void AtNextCommit(Action trick) => scene.App.Faults.BeforeCommit = _ =>
        {
            scene.App.Faults.BeforeCommit = null;
            trick();
            return Task.CompletedTask;
        };

        // a) Saved, but the answer is lost. The same key gives the order.
        AtNextCommit(relay.LoseNextAnswer);
        Assert.Null((await scene.Customer.OrderAsync("K1", line)).IsRefused(503, "database_not_available").RetryAfter);
        var saved = Assert.Single(await database.QueryAsync("SELECT id FROM orders"));
        Assert.Equal((Guid)saved["id"]!, (await scene.Customer.OrderAsync("K1", line)).IsOk().Id);
        await scene.HasOrdersAsync(1, 1);

        // b) Without a key the application must not repeat it by itself.
        AtNextCommit(relay.LoseNextAnswer);
        (await scene.Customer.OrderAsync(null, line)).IsRefused(503, "database_not_available");
        await scene.HasOrdersAsync(2, 2);

        // c) The commit never reaches the database.
        AtNextCommit(relay.BreakBeforeNextMessage);
        (await scene.Customer.OrderAsync("K2", line)).IsRefused(503, "database_not_available");
        await scene.HasOrdersAsync(2, 2);
        (await scene.Customer.OrderAsync("K2", line)).IsCreated();
        await scene.HasOrdersAsync(3, 3);

        // e) The time of the command ends during the commit. The result is just as unknown, so never try_again.
        AtNextCommit(() => throw Faults.CommandTimeout());
        (await scene.Customer.OrderAsync(null, line)).IsRefused(503, "database_not_available");
        await scene.HasOrdersAsync(3, 3);
    }
}

public sealed class TransactionBatchCommitTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_131_d_The_commit_of_a_batch_gets_no_answer()
    {
        var database = await TestDatabase.CreateAsync();
        await using var relay = new TcpRelay(database);
        await using var scene = await OrderScene.StartAsync(
            configure: options => options.ConnectionString = relay.ConnectionString, database: database);
        await database.AddManyOrdersAsync(scene.CustomerId, scene.P1, 2_500, TestClock.TenOClock.UtcDateTime);

        var commits = 0;
        scene.App.Faults.BeforeCommit = _ =>
        {
            commits++;
            if (commits == 2)
            {
                relay.LoseNextAnswer();
            }

            return Task.CompletedTask;
        };
        await scene.App.RunJobAsync();

        var failed = Assert.Single(scene.App.Log("job_failed"));
        Assert.Equal("database_not_available", failed.GetProperty("reason").GetString());
        Assert.Empty(scene.App.Log("job_finished"));
        Assert.Equal(2, commits);
        Assert.Equal(2_000, await database.CountAsync("orders", "status = 'PROCESSING'"));
        Assert.Equal(500, await database.CountAsync("orders", "status = 'PENDING'"));
        await TestApp.UntilAsync(async () => await database.AdvisoryLocksAsync() == 0, "the lock of the job is free", seconds: 5);

        scene.App.Clock.AdvanceSeconds(300);
        Assert.Equal(500, await scene.App.RunJobAsync());
        Assert.Equal(2_500, await database.CountAsync("orders", "status = 'PROCESSING'"));
        Assert.Equal(2_500, await database.CountAsync("audit_entries", "kind = 'order_status_changed'"));
        Assert.Equal(2_500, await database.ScalarAsync<long>("SELECT count(DISTINCT order_id) FROM audit_entries WHERE kind = 'order_status_changed'"));
    }
}
