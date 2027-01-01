using Npgsql;

namespace OrderProcessing.Platform.Database;

/// <summary>No connection to the database could be opened.</summary>
public sealed class DatabaseNotAvailableException(Exception cause)
    : Exception("No connection to the database could be opened.", cause);

/// <summary>
/// The commit got no answer. PostgreSQL may have saved the operation, and nobody can know it, so it is never
/// repeated by the application.
/// </summary>
public sealed class CommitUnansweredException(Exception cause)
    : Exception("The commit got no answer.", cause);

/// <summary>Finds out what a failure of the database means for the caller.</summary>
public static class DatabaseFailures
{
    public static bool IsDeadlock(Exception failure) =>
        Find<CommitUnansweredException>(failure) is null
        && Find<PostgresException>(failure)?.SqlState == PostgresErrorCodes.DeadlockDetected;

    public static bool IsUniqueViolation(Exception failure, string constraint) =>
        Find<PostgresException>(failure) is { SqlState: PostgresErrorCodes.UniqueViolation } violation
        && violation.ConstraintName == constraint;

    /// <summary>One rule for all functions: 503 if the caller can do something by waiting, 500 for every other failure.</summary>
    public static Refusal ToRefusal(Exception failure)
    {
        if (Find<CommitUnansweredException>(failure) is not null || Find<DatabaseNotAvailableException>(failure) is not null)
        {
            return Refusal.DatabaseNotAvailable;
        }

        if (Find<PostgresException>(failure) is { } answer)
        {
            return answer.SqlState switch
            {
                PostgresErrorCodes.DeadlockDetected
                    or PostgresErrorCodes.LockNotAvailable
                    or PostgresErrorCodes.QueryCanceled => Refusal.TryAgain,
                _ when IsConnectionLost(answer) => Refusal.DatabaseNotAvailable,
                _ => Refusal.UnexpectedFailure,
            };
        }

        // Without an answer of the database: either the time of the command is over, or the connection is broken.
        return Find<NpgsqlException>(failure) switch
        {
            null => Refusal.UnexpectedFailure,
            { InnerException: TimeoutException } => Refusal.TryAgain,
            { InnerException: IOException or System.Net.Sockets.SocketException } => Refusal.DatabaseNotAvailable,
            _ => Refusal.UnexpectedFailure,
        };
    }

    /// <summary>True if the database itself said that it ends the connection, so the result of a commit is not known.</summary>
    public static bool IsConnectionLost(PostgresException answer) =>
        answer.SqlState.StartsWith("08", StringComparison.Ordinal)
        || answer.SqlState.StartsWith("57P", StringComparison.Ordinal)
        || answer.SqlState == PostgresErrorCodes.TooManyConnections;

    public static T? Find<T>(Exception? failure)
        where T : Exception
    {
        for (; failure is not null; failure = failure.InnerException)
        {
            if (failure is T found)
            {
                return found;
            }
        }

        return null;
    }
}
