using OrderProcessing.Platform.Database;
using OrderProcessing.Platform.Logging;

namespace OrderProcessing.Audit;

/// <summary>The only way to write an audit entry. Nothing here reads, changes or deletes one.</summary>
public sealed class AuditWriter(TransactionRunner transactions, ILogger<AuditWriter> logger)
{
    /// <summary>Adds the entry of a change. It is saved in the transaction of the change, or neither of them is (BR-016).</summary>
    public static void Add(AppDbContext db, AuditEntry entry) => db.Set<AuditEntry>().Add(entry);

    /// <summary>
    /// Writes the entry of a refusal on its own. If this fails, the refusal stands and the failure is in the system
    /// log (BR-016). It does not stop if the caller breaks the connection.
    /// </summary>
    public async Task WriteRefusalAsync(AuditEntry entry)
    {
        try
        {
            await using var db = await transactions.OpenAsync(CancellationToken.None);
            Add(db, entry);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception failure)
        {
            logger.AuditEntryNotWritten(failure, entry.Kind);
        }
    }
}
