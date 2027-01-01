using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace OrderProcessing.Tests.Integration.Support;

/// <summary>
/// Lets a test stop or break an operation at a fixed place of its work with the database. Only the tests register it; it
/// works on the connection of the job too. A hook that throws replaces the answer of the database by this failure.
/// </summary>
public sealed class Faults : DbCommandInterceptor, IDbTransactionInterceptor, IDbConnectionInterceptor
{
    public Func<DbCommand, Task>? BeforeCommand { get; set; }
    public Func<DbCommand, Task>? AfterCommand { get; set; }
    public Func<DbConnection, Task>? BeforeCommit { get; set; }
    public Func<DbConnection, Task>? BeforeOpen { get; set; }

    public static PostgresException Postgres(string sqlState, string message = "invented by a test") =>
        new(message, "ERROR", "ERROR", sqlState);

    /// <summary>PostgreSQL itself reports a deadlock on this connection, so the transaction is really broken, as after a true one.</summary>
    public static async Task DeadlockAsync(DbCommand command)
    {
        await using var failing = command.Connection!.CreateCommand();
        failing.Transaction = command.Transaction;
        failing.CommandText = "DO $$ BEGIN RAISE EXCEPTION 'invented by a test' USING ERRCODE = '40P01'; END $$";
        await failing.ExecuteNonQueryAsync();
    }

    /// <summary>What Npgsql gives after the time of a command is over.</summary>
    public static NpgsqlException CommandTimeout() =>
        new("Exception while reading from stream", new TimeoutException("Timeout during reading attempt"));

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        await RunAsync(BeforeCommand, command);
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await RunAsync(BeforeCommand, command);
        return result;
    }

    public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        await RunAsync(BeforeCommand, command);
        return result;
    }

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        await RunAsync(AfterCommand, command);
        return result;
    }

    public override async ValueTask<int> NonQueryExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        await RunAsync(AfterCommand, command);
        return result;
    }

    public async ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        await RunAsync(BeforeCommit, transaction.Connection!);
        return result;
    }

    public async ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        await RunAsync(BeforeOpen, connection);
        return result;
    }

    private static Task RunAsync<T>(Func<T, Task>? hook, T argument) => hook?.Invoke(argument) ?? Task.CompletedTask;
}

/// <summary>A place where an operation of the application stops until the test lets it go on.</summary>
public sealed class Gate
{
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(20);

    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Called by the operation.</summary>
    public Task StopHereAsync()
    {
        _reached.TrySetResult();
        return _opened.Task.WaitAsync(LongestWait);
    }

    /// <summary>Called by the test: waits until the operation stands here.</summary>
    public Task ReachedAsync() => _reached.Task.WaitAsync(LongestWait);

    public void Open() => _opened.TrySetResult();
}
