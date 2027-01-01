using Npgsql;

namespace OrderProcessing.Platform.Database;

/// <summary>
/// Adds the options that the locking rules need to the connection string of the setting, so that nobody can forget
/// them. They are part of the string, because a SET is lost when a connection goes back to the pool.
/// </summary>
public sealed class ConnectionStrings(AppSettings settings)
{
    /// <summary>
    /// The largest pool, if the setting names no other number. PostgreSQL allows 100 connections by default, and the job,
    /// a start and an administrator need some of them too.
    /// </summary>
    private const int LargestPool = 80;

    /// <summary>For requests: at most 5 seconds for each lock and 30 for a command (BR-018).</summary>
    public string ForRequests { get; } = WithLimitedPool(Build(settings.DatabaseConnection, lockSeconds: 5, commandSeconds: 30));

    /// <summary>
    /// For a run of the job: without the pool. A connection of the pool would stay open after a failure and keep the
    /// lock of the job (BR-012).
    /// </summary>
    public string ForJob { get; } = WithoutPool(Build(settings.DatabaseConnection, lockSeconds: 5, commandSeconds: 30));

    /// <summary>For the setup: it waits longer, because another instance may be changing the tables at this moment.</summary>
    public string ForSetup { get; } = WithoutPool(Build(settings.DatabaseConnection, lockSeconds: 60, commandSeconds: 120));

    private static NpgsqlConnectionStringBuilder Build(string connectionString, int lockSeconds, int commandSeconds)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString)
        {
            CommandTimeout = commandSeconds,
            IncludeErrorDetail = false,
            PersistSecurityInfo = false,
            // The application signs in with a password. Otherwise each start looks for a Kerberos library that the image lacks.
            GssEncryptionMode = GssEncryptionMode.Disable,
        };
        builder.Options = $"{builder.Options} -c lock_timeout={lockSeconds * 1000}".TrimStart();
        return builder;
    }

    private static string WithLimitedPool(NpgsqlConnectionStringBuilder builder)
    {
        // True only if the setting names a number, also if it is the default of Npgsql.
        if (!builder.ShouldSerialize("Maximum Pool Size"))
        {
            builder.MaxPoolSize = Math.Max(LargestPool, builder.MinPoolSize);
        }

        return builder.ConnectionString;
    }

    private static string WithoutPool(NpgsqlConnectionStringBuilder builder)
    {
        builder.Pooling = false;
        return builder.ConnectionString;
    }
}
