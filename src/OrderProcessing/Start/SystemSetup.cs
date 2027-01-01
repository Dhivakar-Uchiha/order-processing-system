using System.Reflection;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using OrderProcessing.Accounts;
using OrderProcessing.Platform;
using OrderProcessing.Platform.Database;
using OrderProcessing.Platform.Logging;
using OrderProcessing.Products;

namespace OrderProcessing.Start;

/// <summary>A reason why the application must not start. The message is for the person who starts it and holds no secret.</summary>
public sealed class StartRefusedException(string message) : Exception(message);

/// <summary>
/// Prepares the database before the port opens: first the migrations, then everything else in one transaction. Two
/// instances that start together do it one after the other (BR-017).
/// </summary>
public sealed class SystemSetup(
    TransactionRunner transactions,
    ConnectionStrings connections,
    SessionGate sessions,
    FirstAdmin firstAdmin,
    ProductCatalog products,
    SigningKey signingKey,
    TimeProvider clock,
    AppSettings settings,
    ILogger<SystemSetup> logger)
{
    /// <summary>The key of the lock of the setup. Different from the one of the job.</summary>
    public const long LockKey = 4_110_020_002;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var referenceNumber = RequestInfo.NewReferenceNumber();
        using var scope = logger.BeginReference(referenceNumber);

        await using var db = await transactions.OpenAsync(cancellationToken, connections.ForSetup);

        // Not inside a transaction: EF Core takes its own lock for migrations and refuses to run inside another one.
        await db.Database.MigrateAsync(cancellationToken);

        byte[] key;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockKey})", cancellationToken);
            key = await PrepareStateAsync(db, referenceNumber, cancellationToken);
            await firstAdmin.CreateIfMissingAsync(db, settings.AdminPassword, referenceNumber, cancellationToken);
            await transaction.CommitAsync(CancellationToken.None);
        }

        signingKey.Set(key);
        logger.SystemStarted(Version, settings);
    }

    private static string Version =>
        typeof(SystemSetup).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    private async Task<byte[]> PrepareStateAsync(AppDbContext db, string referenceNumber, CancellationToken cancellationToken)
    {
        var state = await db.Set<SystemState>().SingleOrDefaultAsync(cancellationToken);
        if (state is null)
        {
            state = new SystemState
            {
                CurrencyCode = settings.CurrencyCode,
                SigningKey = RandomNumberGenerator.GetBytes(SigningKey.Length),
                SessionIdleSeconds = settings.SessionIdleSeconds,
                SessionMaxSeconds = settings.SessionMaxSeconds,
                CreatedAt = clock.NowUtc(),
            };
            db.Set<SystemState>().Add(state);
            await products.AddSamplesAsync(db, referenceNumber, cancellationToken);
            return state.SigningKey;
        }

        if (state.CurrencyCode != settings.CurrencyCode)
        {
            throw new StartRefusedException(
                $"CurrencyCode: is {settings.CurrencyCode}, but the stored amounts are in {state.CurrencyCode}. "
                + $"The currency cannot change any more. Set CurrencyCode to {state.CurrencyCode}.");
        }

        // First with the times of the start before, so that longer times do not open an ended session again (SEC-012).
        await sessions.RemoveEndedAsync(
            db, TimeSpan.FromSeconds(state.SessionIdleSeconds), TimeSpan.FromSeconds(state.SessionMaxSeconds), cancellationToken);
        state.SessionIdleSeconds = settings.SessionIdleSeconds;
        state.SessionMaxSeconds = settings.SessionMaxSeconds;
        await db.SaveChangesAsync(cancellationToken);
        return state.SigningKey;
    }
}
