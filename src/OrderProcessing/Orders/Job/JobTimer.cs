using OrderProcessing.Platform;
using OrderProcessing.Platform.Database;
using OrderProcessing.Platform.Logging;

namespace OrderProcessing.Orders.Job;

/// <summary>
/// Waits until a run is due, starts it without waiting for its end, and calculates the next due time (D-003). The due
/// time comes from the stored start, so it counts for the whole system. A stopwatch measures the interval too, because a
/// clock that is set back would otherwise delay the next run by the same time.
/// </summary>
public sealed class JobTimer(PendingOrdersJob job, TimeProvider clock, AppSettings settings, ILogger<JobTimer> logger)
    : BackgroundService
{
    private static readonly TimeSpan LongestWaitAfterFailure = TimeSpan.FromSeconds(60);

    private readonly TimeSpan _interval = TimeSpan.FromSeconds(settings.JobIntervalSeconds);

    /// <summary>The stored start that was seen last, and the stopwatch since when it has been known.</summary>
    private DateTime? _seenStart;
    private long _seenSince;

    /// <summary>Set if the next attempt depends only on the stopwatch: after a run of somebody else or a failure.</summary>
    private (long Since, TimeSpan Wait)? _pause;

    private Task _run = Task.CompletedTask;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await LookAtStoredStartAsync(stoppingToken);
            while (true)
            {
                await WaitUntilDueAsync(stoppingToken);
                await TryStartAsync(stoppingToken);
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // The application stops. The run was told too: it finishes its open batch. The host waits for it, but not
            // longer than its own limit for stopping.
            await _run;
        }
    }

    private async Task LookAtStoredStartAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            var began = clock.GetTimestamp();
            try
            {
                See(await job.ReadLastStartAsync(stoppingToken), clock.GetTimestamp());
                return;
            }
            catch (Exception failure) when (!stoppingToken.IsCancellationRequested)
            {
                LogFailedStart(failure, began);
                await WaitUntilDueAsync(stoppingToken);
            }
        }
    }

    private async Task TryStartAsync(CancellationToken stoppingToken)
    {
        var began = clock.GetTimestamp();
        _pause = null;
        try
        {
            switch (await job.TryStartAsync(KnownStart(), stoppingToken))
            {
                case StartResult.Started started:
                    _seenStart = started.StartedAt;
                    _seenSince = started.Timestamp;
                    _run = started.Run.RunAsync(stoppingToken);
                    break;
                case StartResult.TooEarly tooEarly:
                    See(tooEarly.LastStartedAt, clock.GetTimestamp());
                    break;
                case StartResult.AnotherRunWorks:
                    _pause = (began, _interval);
                    break;
            }
        }
        catch (Exception failure) when (!stoppingToken.IsCancellationRequested)
        {
            LogFailedStart(failure, began);
        }
    }

    /// <summary>The stored start, if it has been known for a whole interval by the stopwatch, else null.</summary>
    private DateTime? KnownStart() => clock.GetElapsedTime(_seenSince) >= _interval ? _seenStart : null;

    private void See(DateTime? storedStart, long timestamp)
    {
        _pause = null;
        if (storedStart != _seenStart || storedStart is null)
        {
            _seenStart = storedStart;
            _seenSince = timestamp;
        }
    }

    private void LogFailedStart(Exception failure, long began)
    {
        using var scope = logger.BeginReference(RequestInfo.NewReferenceNumber());
        logger.JobFailed(
            failure, DatabaseFailures.ToRefusal(failure).Code, clock.GetElapsedTime(began).TotalMilliseconds, movedOrders: 0);
        _pause = (clock.GetTimestamp(), _interval < LongestWaitAfterFailure ? _interval : LongestWaitAfterFailure);
    }

    /// <summary>A waiting time can end a little too early, so the rest is calculated again until nothing is left.</summary>
    private async Task WaitUntilDueAsync(CancellationToken stoppingToken)
    {
        while (TimeUntilDue() is var wait && wait > TimeSpan.Zero)
        {
            await Task.Delay(RoundedUp(wait), clock, stoppingToken);
        }

        stoppingToken.ThrowIfCancellationRequested();
    }

    private TimeSpan TimeUntilDue()
    {
        if (_pause is { } pause)
        {
            return pause.Wait - clock.GetElapsedTime(pause.Since);
        }

        if (_seenStart is not { } start)
        {
            return TimeSpan.Zero;
        }

        var byClock = start + _interval - clock.NowUtc();
        var byStopwatch = _interval - clock.GetElapsedTime(_seenSince);
        return byClock < byStopwatch ? byClock : byStopwatch;
    }

    private static TimeSpan RoundedUp(TimeSpan wait) => TimeSpan.FromMilliseconds(Math.Ceiling(wait.TotalMilliseconds));
}
