using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

/// <summary>Several instances of the application with one database: one run at a time, one start in each interval (BR-012).</summary>
public sealed class JobInstancesTests : JobTestBase
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_042_a_Two_instances_are_due_together()
    {
        var (database, customer, product) = await PreparedAsync(At(9, 55));
        await using var _ = database;
        await database.AddManyOrdersAsync(customer, product, 100, At(9, 50));
        await using var a = await StartWithTimerAsync(database, At(9, 59, 59));
        await using var b = await StartWithTimerAsync(database, At(9, 59, 59));
        var timerA = new JobTimerDriver(a);
        var timerB = new JobTimerDriver(b);
        await timerA.SettledAsync();
        await timerB.SettledAsync();

        await using (var hold = await Hold.OrderAsync(database, await PendingOrderNumberAsync(database, 50)))
        {
            a.Clock.AdvanceSeconds(1);
            var connectionOfA = Assert.Single(await hold.WaitForAsync(1));
            await timerB.AdvanceSecondsAsync(1);
            await AssertOnlyAWorksAsync(connectionOfA, skippedByB: 1);

            await timerA.AdvanceSecondsAsync(300, withOpenRun: true);
            await timerB.AdvanceSecondsAsync(300);
            await AssertOnlyAWorksAsync(connectionOfA, skippedByB: 2);
            Assert.Equal("another run works", Reason(Assert.Single(a.Log("job_skipped"))));
        }

        await timerA.SettledAsync();
        Assert.Equal(100, Moved(Assert.Single(a.Log("job_finished"))));
        Assert.Empty(b.Log("job_started", "job_finished", "job_failed"));
        await AssertStatusesAsync(database, pending: 0, processing: 100);
        await AssertEachMovedOnceAsync(database, 100);

        async Task AssertOnlyAWorksAsync(int connectionOfA, int skippedByB)
        {
            var skipped = b.Log("job_skipped");
            Assert.Equal(skippedByB, skipped.Count);
            Assert.All(skipped, entry => Assert.Equal("another run works", Reason(entry)));
            var locks = await database.QueryAsync(
                "SELECT pid, granted FROM pg_locks WHERE locktype = 'advisory' AND database = (SELECT oid FROM pg_database WHERE datname = current_database())");
            var held = Assert.Single(locks);
            Assert.Equal((connectionOfA, true), (held["pid"], held["granted"]));
            Assert.Single(a.Log("job_started"));
            Assert.Empty(b.Log("job_started"));
            Assert.Equal(TenOClock, await database.LastJobStartAsync());
        }
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_042_b_Two_processes_are_due_together()
    {
        var (database, customer, product) = await PreparedAsync();
        await using var _ = database;
        await using var a = await ProgramProcess.Start(database.ConnectionString, ("JobIntervalSeconds", "1")).RunningAsync();
        await using var b = await ProgramProcess.Start(database.ConnectionString, ("JobIntervalSeconds", "1")).RunningAsync();

        await using (var hold = await Hold.TableAsync(database, "audit_entries"))
        {
            await database.AddManyOrdersAsync(customer, product, 100, DateTime.UtcNow.AddSeconds(-5));
            await hold.WaitForAsync(1);
            var (startedA, startedB) = (Count(a, "job_started"), Count(b, "job_started"));
            var (skippedA, skippedB) = (AnotherRunWorks(a), AnotherRunWorks(b));

            await Task.Delay(TimeSpan.FromSeconds(4));

            Assert.Equal((startedA, startedB), (Count(a, "job_started"), Count(b, "job_started")));
            // A second run could also have started just before the numbers were read. So exactly one may be open.
            var (openA, openB) = (startedA - Count(a, "job_finished", "job_failed"), startedB - Count(b, "job_finished", "job_failed"));
            Assert.Equal(1, openA + openB);
            var (other, skippedBefore) = openA == 1 ? (b, skippedB) : (a, skippedA);
            Assert.True(AnotherRunWorks(other) - skippedBefore >= 2, "The other process should have skipped at least 2 runs.");
        }

        await TestApp.UntilAsync(async () => await database.CountAsync("orders", "status = 'PROCESSING'") == 100, "all orders are moved");
        await AssertEachMovedOnceAsync(database, 100);
        Assert.Equal(0, Count(a, "job_failed") + Count(b, "job_failed"));

        static int Count(ProgramProcess program, params string[] events) => TestApp.ReadLog(program.LogFolder, events).Count;
        static int AnotherRunWorks(ProgramProcess program) =>
            TestApp.ReadLog(program.LogFolder, "job_skipped").Count(entry => Reason(entry) == "another run works");
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_047_An_instance_is_killed_during_a_run()
    {
        var (database, customer, product) = await PreparedAsync();
        await using var _ = database;
        await database.AddManyOrdersAsync(customer, product, 1_500, DateTime.UtcNow.AddMinutes(-1));
        await using (var hold = await Hold.OrderAsync(database, await PendingOrderNumberAsync(database, 1_400)))
        {
            await using var a = ProgramProcess.Start(database.ConnectionString);
            var connectionOfA = Assert.Single(await hold.WaitForAsync(1, TimeSpan.FromSeconds(30)));
            await a.KillAsync();
            await hold.ReleaseAsync();
            await TestApp.UntilAsync(
                async () => await database.CountAsync("pg_stat_activity", "pid = $1", connectionOfA) == 0
                    && await database.AdvisoryLocksAsync() == 0,
                "the connection of the killed instance is gone, and its lock too");
        }

        await AssertStatusesAsync(database, pending: 500, processing: 1_000);

        var start = (await database.LastJobStartAsync())!.Value;
        await using var b = await StartWithTimerAsync(database, start.AddSeconds(300));
        await new JobTimerDriver(b).SettledAsync();
        Assert.Equal(start.AddSeconds(300), await database.LastJobStartAsync());
        Assert.Equal(500, Moved(Assert.Single(b.Log("job_finished"))));
        await AssertStatusesAsync(database, pending: 0, processing: 1_500);
        await AssertEachMovedOnceAsync(database, 1_500);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_048_Two_instances_started_120_seconds_apart()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var a = await StartWithTimerAsync(database, TenOClock);
        var timerA = new JobTimerDriver(a);
        await timerA.AdvanceSecondsAsync(120);
        await using var b = await StartWithTimerAsync(database, At(10, 2));
        var timerB = new JobTimerDriver(b);
        await timerB.SettledAsync();

        var starts = new List<DateTime> { (await database.LastJobStartAsync())!.Value };
        var skippedAt = new List<int>();
        for (var second = 121; second <= 900; second++)
        {
            var firedBefore = a.Clock.TimersFired + b.Clock.TimersFired;
            await timerA.AdvanceSecondsAsync(1);
            if (a.Clock.TimersFired + b.Clock.TimersFired > firedBefore)
            {
                await TestApp.UntilAsync(async () => await database.AdvisoryLocksAsync() == 0, "the connection of the run is gone");
                await NoteStartAsync();
            }

            firedBefore = b.Clock.TimersFired;
            await timerB.AdvanceSecondsAsync(1);
            if (b.Clock.TimersFired > firedBefore)
            {
                await NoteStartAsync();
                if (b.Log("job_skipped").Count > skippedAt.Count)
                {
                    skippedAt.Add(second);
                }
            }
        }

        Assert.Equal([TenOClock, At(10, 5), At(10, 10), At(10, 15)], starts);
        Assert.Equal(4, a.Log("job_started").Count + b.Log("job_started").Count);
        Assert.Equal([300, 600, 900], skippedAt);
        var skipped = b.Log("job_skipped");
        Assert.Equal(3, skipped.Count);
        Assert.All(skipped, entry => Assert.Equal("started already in this interval", Reason(entry)));

        async Task NoteStartAsync()
        {
            var stored = (await database.LastJobStartAsync())!.Value;
            if (stored != starts[^1])
            {
                starts.Add(stored);
            }
        }
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_051_The_clock_is_set_back_two_instances()
    {
        var (database, customer, product) = await PreparedAsync();
        await using var _ = database;
        await database.AddManyOrdersAsync(customer, product, 50, At(7, 0));
        await using var a = await StartWithTimerAsync(database, TenOClock);
        var timerA = new JobTimerDriver(a);
        await timerA.SettledAsync();
        Assert.Equal(TenOClock, await database.LastJobStartAsync());
        await using var b = await StartWithTimerAsync(database, TenOClock);
        var timerB = new JobTimerDriver(b);
        await timerB.SettledAsync();

        a.Clock.MoveClockOnly(TimeSpan.FromHours(-2));
        b.Clock.MoveClockOnly(TimeSpan.FromHours(-2));
        for (var interval = 1; interval <= 2; interval++)
        {
            await timerA.AdvanceSecondsAsync(300);
            Assert.Equal(At(8, 5 * interval), await database.LastJobStartAsync());
            await TestApp.UntilAsync(async () => await database.AdvisoryLocksAsync() == 0, "the connection of the run is gone");
            await timerB.AdvanceSecondsAsync(300);
            Assert.Equal(At(8, 5 * interval), await database.LastJobStartAsync());
            Assert.Equal(interval + 1, a.Log("job_started").Count);
            var skipped = b.Log("job_skipped");
            Assert.Equal(interval, skipped.Count);
            Assert.Equal("started already in this interval", Reason(skipped[^1]));
        }

        Assert.Empty(b.Log("job_started"));
        Assert.Empty(a.Log("job_skipped"));
        await AssertStatusesAsync(database, pending: 0, processing: 50);
        await AssertEachMovedOnceAsync(database, 50);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_053_b_The_connection_is_slow_and_another_instance_runs_meanwhile()
    {
        var (database, _, _) = await PreparedAsync(TenOClock);
        await using var __ = database;
        await using var a = await StartWithTimerAsync(database, TenOClock, settings: ("JobIntervalSeconds", "5"));
        await using var b = await StartWithTimerAsync(database, TenOClock, settings: ("JobIntervalSeconds", "5"));
        var timerA = new JobTimerDriver(a);
        var timerB = new JobTimerDriver(b);
        await timerA.SettledAsync();
        await timerB.SettledAsync();

        var gate = JobScheduleTests.HoldNextConnection(a);
        a.Clock.AdvanceSeconds(5);
        await gate.ReachedAsync();
        await timerB.AdvanceSecondsAsync(5);
        Assert.Equal(At(10, 0, 5), await database.LastJobStartAsync());
        await timerB.AdvanceSecondsAsync(5);
        Assert.Equal(At(10, 0, 10), await database.LastJobStartAsync());
        Assert.Equal(2, b.Log("job_started").Count);
        await TestApp.UntilAsync(async () => await database.AdvisoryLocksAsync() == 0, "the run of B is over");

        a.Clock.AdvanceSeconds(7);
        gate.Open();
        await TestApp.UntilAsync(() => a.Log("job_skipped", "job_started", "job_failed").Count == 1, "the attempt of A has ended");
        await timerA.SettledAsync();
        Assert.Equal("started already in this interval", Reason(Assert.Single(a.Log("job_skipped"))));
        Assert.Equal(At(10, 0, 10), await database.LastJobStartAsync());
        await TestApp.UntilAsync(async () => await database.AdvisoryLocksAsync() == 0, "A has given the lock back");

        await timerA.AdvanceAsync(TimeSpan.FromMilliseconds(2_999));
        Assert.Equal(At(10, 0, 10), await database.LastJobStartAsync());
        await timerA.AdvanceAsync(TimeSpan.FromMilliseconds(1));
        Assert.Equal(At(10, 0, 15), await database.LastJobStartAsync());
        Assert.Single(a.Log("job_started"));
    }
}
