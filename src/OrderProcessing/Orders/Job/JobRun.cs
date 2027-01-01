using Microsoft.EntityFrameworkCore;
using OrderProcessing.Audit;
using OrderProcessing.Platform;
using OrderProcessing.Platform.Database;
using OrderProcessing.Platform.Logging;

namespace OrderProcessing.Orders.Job;

/// <summary>
/// One run of the job. It owns the connection that holds the lock and closes it at the end in every case, so a run that
/// fails never holds up the next one.
/// </summary>
/// <param name="latestCreation">
/// The time of the youngest order that this run moves. It is fixed at the start, so orders that arrive meanwhile cannot
/// keep the run going for ever.
/// </param>
public sealed class JobRun(
    AppDbContext db, string referenceNumber, DateTime latestCreation, long startedTimestamp, TimeProvider clock, ILogger logger)
{
    public const string ApplicationStops = "application stops";

    private sealed record Batch(int Size);

    /// <summary>
    /// Moves the orders in batches of 1,000 and gives the number of moved orders. Never throws. If the application
    /// stops, the open batch is finished and no further one begins.
    /// </summary>
    public async Task<int> RunAsync(CancellationToken stopping)
    {
        using var scope = logger.BeginReference(referenceNumber);
        var moved = 0;
        var isComplete = false;
        Exception? failure = null;
        try
        {
            while (!isComplete && !stopping.IsCancellationRequested)
            {
                var batch = await TransactionRunner.RunOnAsync<Batch>(db, MoveBatchAsync, CancellationToken.None);
                moved += batch.Value.Size;
                isComplete = batch.Value.Size == 0;
            }
        }
        catch (Exception caught)
        {
            failure = caught;
        }

        // The connection is closed before the entry is written: who reads that a run has ended can rely on a free lock.
        var durationMs = clock.GetElapsedTime(startedTimestamp).TotalMilliseconds;
        await CloseAsync();
        if (isComplete)
        {
            logger.JobFinished(durationMs, moved);
        }
        else
        {
            logger.JobFailed(
                failure, failure is null ? ApplicationStops : DatabaseFailures.ToRefusal(failure).Code, durationMs, moved);
        }

        return moved;
    }

    private async Task<Result<Batch>> MoveBatchAsync(AppDbContext context, CancellationToken cancellationToken)
    {
        // A statement that waited for a row checks its condition again on the new version of the row, so an order that
        // was cancelled meanwhile is skipped (BR-003).
        var now = clock.NowUtc();
        var ids = await context.Database.SqlQuery<Guid>(
            $"""
             WITH due AS (
               SELECT id FROM orders WHERE status = 'PENDING' AND created_at <= {latestCreation}
               ORDER BY created_at, id LIMIT 1000 FOR UPDATE
             )
             UPDATE orders o SET status = 'PROCESSING', updated_at = {now} FROM due WHERE o.id = due.id
             RETURNING o.id AS "Value"
             """).ToListAsync(cancellationToken);

        var at = clock.NowUtc();
        foreach (var id in ids)
        {
            AuditWriter.Add(context, StatusChange.Entry(
                id, OrderStatus.Pending, OrderStatus.Processing, at, referenceNumber, accountId: null));
        }

        await context.SaveChangesAsync(cancellationToken);
        return new Batch(ids.Count);
    }

    /// <summary>A connection that is already broken can fail once more while it is closed. Its lock is free all the same.</summary>
    private async Task CloseAsync()
    {
        try
        {
            await db.DisposeAsync();
        }
        catch (Exception failure)
        {
            logger.ConnectionNotClosed(failure);
        }
    }
}
