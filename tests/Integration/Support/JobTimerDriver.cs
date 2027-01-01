namespace OrderProcessing.Tests.Integration.Support;

/// <summary>
/// Moves the clock of an application whose job timer runs. It goes at most to the next due time in one step. When the timer
/// has fired, it waits in real time until this attempt has ended and the timer waits again.
/// </summary>
public sealed class JobTimerDriver(TestApp app)
{
    private TestClock Clock => app.Clock;

    /// <summary>The runs that have started and not yet ended, by their reference numbers.</summary>
    public int OpenRuns
    {
        get
        {
            var entries = app.Log("job_started", "job_finished", "job_failed");
            var ended = entries.Where(entry => Event(entry) != "job_started").Select(Reference).ToHashSet();
            return entries.Count(entry => Event(entry) == "job_started" && !ended.Contains(Reference(entry)));
        }
    }

    /// <param name="withOpenRun">True if the test itself holds a run, so that it cannot end.</param>
    public Task SettledAsync(bool withOpenRun = false) => TestApp.UntilAsync(
        () => Clock.UntilNextTimer is not null && OpenRuns == (withOpenRun ? 1 : 0),
        "the attempt of the job has ended, and its timer waits again");

    public Task AdvanceSecondsAsync(double seconds, bool withOpenRun = false) =>
        AdvanceAsync(TimeSpan.FromSeconds(seconds), withOpenRun);

    public async Task AdvanceAsync(TimeSpan time, bool withOpenRun = false)
    {
        await SettledAsync(withOpenRun);
        while (time > TimeSpan.Zero)
        {
            var step = Clock.UntilNextTimer!.Value < time ? Clock.UntilNextTimer.Value : time;
            var firedBefore = Clock.TimersFired;
            Clock.Advance(step);
            time -= step;
            if (Clock.TimersFired > firedBefore)
            {
                await SettledAsync(withOpenRun);
            }
        }
    }

    private static string Event(System.Text.Json.JsonElement entry) => entry.GetProperty("event").GetString()!;

    private static string Reference(System.Text.Json.JsonElement entry) => entry.GetProperty("referenceNumber").GetString()!;
}
