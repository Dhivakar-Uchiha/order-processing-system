using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace OrderProcessing.Platform.Database;

/// <summary>Opens connections, and runs work in one transaction that is repeated after a deadlock (BR-018).</summary>
public sealed class TransactionRunner(IDbContextFactory<AppDbContext> contexts)
{
    /// <summary>A-016: at most 3 repetitions, so at most 4 attempts.</summary>
    public const int MaxRepetitions = 3;

    /// <summary>Gives a context with an open connection, for reading and for single statements.</summary>
    public async Task<AppDbContext> OpenAsync(CancellationToken cancellationToken, string? connectionString = null)
    {
        var db = await contexts.CreateDbContextAsync(cancellationToken);
        try
        {
            if (connectionString is not null)
            {
                db.Database.SetConnectionString(connectionString);
            }

            await db.Database.OpenConnectionAsync(cancellationToken);
            return db;
        }
        catch (Exception failure)
        {
            await db.DisposeAsync();
            if (failure is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new DatabaseNotAvailableException(failure);
        }
    }

    /// <summary>
    /// Runs the work with a fresh context for each attempt. The work must change nothing outside the database. If it
    /// gives a refusal, everything is rolled back.
    /// </summary>
    public async Task<Result<T>> RunAsync<T>(
        Func<AppDbContext, CancellationToken, Task<Result<T>>> work, CancellationToken cancellationToken)
        where T : notnull
    {
        for (var repetitions = 0; ; repetitions++)
        {
            try
            {
                await using var db = await OpenAsync(cancellationToken);
                return await RunOnceAsync(db, work, cancellationToken);
            }
            catch (Exception failure) when (repetitions < MaxRepetitions && DatabaseFailures.IsDeadlock(failure))
            {
                // The database has rolled the attempt back completely, so it can be repeated.
            }
        }
    }

    /// <summary>The same on a connection that the caller owns, for the job, whose connection holds a lock.</summary>
    public static async Task<Result<T>> RunOnAsync<T>(
        AppDbContext db, Func<AppDbContext, CancellationToken, Task<Result<T>>> work, CancellationToken cancellationToken)
        where T : notnull
    {
        for (var repetitions = 0; ; repetitions++)
        {
            try
            {
                return await RunOnceAsync(db, work, cancellationToken);
            }
            catch (Exception failure) when (repetitions < MaxRepetitions && DatabaseFailures.IsDeadlock(failure))
            {
                // See above.
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private static async Task<Result<T>> RunOnceAsync<T>(
        AppDbContext db, Func<AppDbContext, CancellationToken, Task<Result<T>>> work, CancellationToken cancellationToken)
        where T : notnull
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var result = await work(db, cancellationToken);
        if (result.Refusal is null)
        {
            await CommitAsync(transaction);
        }

        return result;
    }

    /// <summary>A commit is never cancelled, because then nobody would know whether the operation was saved.</summary>
    private static async Task CommitAsync(IDbContextTransaction transaction)
    {
        try
        {
            await transaction.CommitAsync(CancellationToken.None);
        }
        catch (Exception failure) when (
            DatabaseFailures.Find<PostgresException>(failure) is not { } answer || DatabaseFailures.IsConnectionLost(answer))
        {
            throw new CommitUnansweredException(failure);
        }
    }
}
