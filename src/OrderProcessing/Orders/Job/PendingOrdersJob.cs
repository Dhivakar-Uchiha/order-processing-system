using Microsoft.EntityFrameworkCore;
using OrderProcessing.Platform;
using OrderProcessing.Platform.Database;
using OrderProcessing.Platform.Logging;

namespace OrderProcessing.Orders.Job;

/// <summary>What became of one attempt to start a run.</summary>
public abstract record StartResult
{
    private StartResult()
    {
    }

    /// <param name="StartedAt">The time that was stored as the last start.</param>
    /// <param name="Timestamp">The stopwatch at the same moment.</param>
    public sealed record Started(JobRun Run, DateTime StartedAt, long Timestamp) : StartResult;

    /// <summary>The lock is taken: a run is working, here or on another instance.</summary>
    public sealed record AnotherRunWorks : StartResult;

    /// <param name="LastStartedAt">The start that is stored now.</param>
    public sealed record TooEarly(DateTime? LastStartedAt) : StartResult;
}

/// <summary>
/// Starts runs of the background job (FR-004). At most one run works at any time, and at most one starts in each
/// interval, also with several instances (BR-012): a lock of the database guards the run, and the time of the last
/// start is stored there.
/// </summary>
public sealed class PendingOrdersJob(
    TransactionRunner transactions,
    ConnectionStrings connections,
    TimeProvider clock,
    AppSettings settings,
    ILogger<PendingOrdersJob> logger)
{
    public const string AnotherRunWorks = "another run works";
    public const string StartedAlready = "started already in this interval";

    /// <summary>The key of the lock. Any fixed number that nobody else uses in this database.</summary>
    public const long LockKey = 4_110_020_001;

    public async Task<DateTime?> ReadLastStartAsync(CancellationToken cancellationToken)
    {
        await using var db = await transactions.OpenAsync(cancellationToken);
        return await ReadLastStartAsync(db, cancellationToken);
    }

    /// <summary>
    /// Tries to start a run. The run gets a connection of its own without the pool. Closing it frees the lock, and this
    /// happens in every case: here if no run starts, else at the end of the run.
    /// </summary>
    /// <param name="knownStart">
    /// The stored start that the caller has known, unchanged, for a whole interval by its stopwatch, else null. If it is
    /// still stored, nobody has started since and the interval has really passed, whatever a changed clock shows.
    /// </param>
    public async Task<StartResult> TryStartAsync(DateTime? knownStart, CancellationToken cancellationToken)
    {
        var referenceNumber = RequestInfo.NewReferenceNumber();
        using var scope = logger.BeginReference(referenceNumber);

        var db = await transactions.OpenAsync(cancellationToken, connections.ForJob);
        var isStarted = false;
        try
        {
            if (!await TryLockAsync(db, cancellationToken))
            {
                logger.JobSkipped(AnotherRunWorks);
                return new StartResult.AnotherRunWorks();
            }

            // Only now, because a slow connection could make this time older than the start of another instance.
            var timestamp = clock.GetTimestamp();
            var startedAt = clock.NowUtcInMilliseconds();
            if (!await TryClaimAsync(db, startedAt, knownStart, cancellationToken))
            {
                logger.JobSkipped(StartedAlready);
                return new StartResult.TooEarly(await ReadLastStartAsync(db, cancellationToken));
            }

            logger.JobStarted();
            var run = new JobRun(db, referenceNumber, startedAt.AddSeconds(-settings.MinimumOrderAgeSeconds), timestamp, clock, logger);
            isStarted = true;
            return new StartResult.Started(run, startedAt, timestamp);
        }
        finally
        {
            if (!isStarted)
            {
                await db.DisposeAsync();
            }
        }
    }

    private static async Task<bool> TryLockAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var answers = await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock({LockKey}) AS \"Value\"")
            .ToListAsync(cancellationToken);
        return answers.Single();
    }

    private async Task<bool> TryClaimAsync(
        AppDbContext db, DateTime startedAt, DateTime? knownStart, CancellationToken cancellationToken)
    {
        var latestStartBefore = startedAt.AddSeconds(-settings.JobIntervalSeconds);
        return await db.Set<JobState>()
            .Where(state => state.Name == JobState.PendingOrders
                && (state.LastStartedAt == null
                    || state.LastStartedAt <= latestStartBefore
                    || (knownStart != null && state.LastStartedAt == knownStart)))
            .ExecuteUpdateAsync(state => state.SetProperty(s => s.LastStartedAt, startedAt), cancellationToken) == 1;
    }

    private static Task<DateTime?> ReadLastStartAsync(AppDbContext db, CancellationToken cancellationToken) =>
        db.Set<JobState>().AsNoTracking().Where(state => state.Name == JobState.PendingOrders)
            .Select(state => state.LastStartedAt).SingleAsync(cancellationToken);
}
