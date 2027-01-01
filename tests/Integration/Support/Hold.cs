using System.Diagnostics;
using Npgsql;

namespace OrderProcessing.Tests.Integration.Support;

/// <summary>
/// Holds rows, a table or a lock with a connection of the test, so that an operation of the application has to wait at a
/// known place. The race is forced and never left to luck: a test that does not see the waiting fails.
/// </summary>
public sealed class Hold : IAsyncDisposable
{
    /// <summary>
    /// Counts from the first connection that waits. Less than the lock_timeout of the application, which is 5 seconds: after
    /// that time connections give up, so too many could become the right number.
    /// </summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(4.5);

    /// <summary>Only for a busy computer, and no expectation of a case: nobody waits yet, so nobody can give up.</summary>
    private static readonly TimeSpan LongestWaitForTheFirst = TimeSpan.FromSeconds(15);

    private readonly TestDatabase _database;
    private readonly NpgsqlConnection _connection;
    private readonly NpgsqlTransaction _transaction;

    private Hold(TestDatabase database, NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        _database = database;
        _connection = connection;
        _transaction = transaction;
    }

    public int ProcessId => _connection.ProcessID;

    /// <summary>Runs the statement in an open transaction. Its locks stay until the hold is released.</summary>
    public static async Task<Hold> TakeAsync(TestDatabase database, string sql, params object?[] values)
    {
        var connection = await database.OpenAsync();
        var transaction = await connection.BeginTransactionAsync();
        var hold = new Hold(database, connection, transaction);
        await hold.ExecuteAsync(sql, values);
        return hold;
    }

    public static Task<Hold> ProductAsync(TestDatabase database, Guid id) =>
        TakeAsync(database, "SELECT 1 FROM products WHERE id = $1 FOR UPDATE", id);

    public static Task<Hold> OrderAsync(TestDatabase database, Guid id) =>
        TakeAsync(database, "SELECT 1 FROM orders WHERE id = $1 FOR UPDATE", id);

    public static Task<Hold> AccountAsync(TestDatabase database, Guid id) =>
        TakeAsync(database, "SELECT 1 FROM accounts WHERE id = $1 FOR UPDATE", id);

    public static Task<Hold> TableAsync(TestDatabase database, string table) =>
        TakeAsync(database, $"LOCK TABLE {table} IN ACCESS EXCLUSIVE MODE");

    public async Task ExecuteAsync(string sql, params object?[] values)
    {
        await using var command = TestDatabase.Command(_connection, sql, values);
        command.Transaction = _transaction;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Waits until exactly this many connections of this database wait, directly or behind each other, for this hold.
    /// Gives their process IDs, the one that began to wait first at the start.
    /// </summary>
    /// <param name="atMost">One limit for everything, if the operation has to do other long work before it waits.</param>
    public Task<IReadOnlyList<int>> WaitForAsync(int waiting, TimeSpan? atMost = null) =>
        WaitUntilBlockedAsync(_database, ProcessId, waiting, atMost);

    public static async Task<IReadOnlyList<int>> WaitUntilBlockedAsync(
        TestDatabase database, int blocker, int waiting, TimeSpan? atMost = null)
    {
        const string Sql = """
            WITH RECURSIVE waiting AS (
              SELECT a.pid, a.query_start, pg_blocking_pids(a.pid) AS blockers FROM pg_stat_activity a
              WHERE a.datname = current_database() AND a.wait_event_type = 'Lock'
            ), behind AS (
              SELECT pid, query_start FROM waiting WHERE $1 = ANY(blockers)
              UNION
              SELECT w.pid, w.query_start FROM waiting w JOIN behind b ON b.pid = ANY(w.blockers)
            )
            SELECT pid FROM behind ORDER BY query_start
            """;
        var limit = atMost ?? LongestWaitForTheFirst;
        var oneHasWaited = false;
        var watch = Stopwatch.StartNew();
        List<int> found = [];
        while (watch.Elapsed < limit)
        {
            found = [.. (await database.QueryAsync(Sql, blocker)).Select(row => (int)row["pid"]!)];
            if (found.Count == waiting)
            {
                return found;
            }

            if (atMost is null && !oneHasWaited && found.Count > 0)
            {
                oneHasWaited = true;
                limit = watch.Elapsed + LongestWait;
            }

            await Task.Delay(15);
        }

        Assert.Fail($"{waiting} connections should wait for connection {blocker}, but {found.Count} do.");
        return found;
    }

    public async Task ReleaseAsync()
    {
        if (_connection.State == System.Data.ConnectionState.Open)
        {
            await _transaction.RollbackAsync();
            await _connection.CloseAsync();
        }
    }

    public async Task CommitAsync()
    {
        await _transaction.CommitAsync();
        await _connection.CloseAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await ReleaseAsync();
        await _connection.DisposeAsync();
    }
}
