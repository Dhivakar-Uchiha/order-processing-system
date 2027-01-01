using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class JobTimerTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_039_The_timer_starts_each_run()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database, options => options.WithJobTimer = true);
        var timer = new JobTimerDriver(app);
        var tenOClock = TestClock.TenOClock.UtcDateTime;
        await timer.SettledAsync();
        Assert.Equal(tenOClock, await database.LastJobStartAsync());

        await timer.AdvanceSecondsAsync(299);
        Assert.Single(app.Log("job_started"));

        for (var run = 1; run <= 4; run++)
        {
            await timer.AdvanceSecondsAsync(run == 1 ? 1 : 300);
            Assert.Equal(tenOClock.AddSeconds(run * 300), await database.LastJobStartAsync());
            Assert.Equal(run + 1, app.Log("job_started").Count);
        }

        Assert.Empty(app.Log("job_skipped", "job_failed"));
    }
}
