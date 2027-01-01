using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

/// <summary>The cases with the timer are only as good as the test clock, so it is checked itself first. No case of the plan.</summary>
public sealed class JobTestClockTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task The_test_clock_fires_its_timers_by_the_stopwatch()
    {
        var clock = new TestClock();
        var fired = 0;
        var began = clock.GetTimestamp();
        using var timer = clock.CreateTimer(_ => fired++, null, TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);
        Assert.Equal((1, 0), (clock.TimersCreated, clock.TimersFired));
        Assert.Equal(TimeSpan.FromSeconds(10), clock.UntilNextTimer);

        clock.AdvanceSeconds(9.999);
        Assert.Equal(0, fired);
        Assert.Equal(TimeSpan.FromMilliseconds(1), clock.UntilNextTimer);

        // Only the clock: neither the stopwatch nor a timer notices it.
        clock.MoveClockOnly(TimeSpan.FromHours(-2));
        Assert.Equal(new DateTime(2027, 1, 4, 8, 0, 9, 999, DateTimeKind.Utc), clock.UtcNow);
        Assert.Equal(TimeSpan.FromSeconds(9.999), clock.GetElapsedTime(began));
        clock.MoveClockOnly(TimeSpan.FromHours(5));
        Assert.Equal(0, fired);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal((1, 1), (fired, clock.TimersFired));
        Assert.Null(clock.UntilNextTimer);
        clock.AdvanceSeconds(100);
        Assert.Equal(1, fired);

        // The way in which the job waits.
        var delay = Task.Delay(TimeSpan.FromSeconds(5), clock);
        clock.AdvanceSeconds(4);
        Assert.False(delay.IsCompleted);
        clock.AdvanceSeconds(1);
        await delay.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((2, 2), (clock.TimersCreated, clock.TimersFired));

        // A timer that repeats is one of the limits and is not counted. A stopped one is forgotten.
        using var repeating = clock.CreateTimer(_ => { }, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        var stopped = clock.CreateTimer(_ => fired++, null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
        await stopped.DisposeAsync();
        Assert.Null(clock.UntilNextTimer);
        clock.AdvanceSeconds(120);
        Assert.Equal((3, 2, 1), (clock.TimersCreated, clock.TimersFired, fired));
    }
}
