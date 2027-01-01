using Microsoft.EntityFrameworkCore;
using OrderProcessing.Audit;
using OrderProcessing.Platform;
using OrderProcessing.Platform.Database;
using OrderProcessing.Platform.Logging;

namespace OrderProcessing.Accounts;

/// <summary>Creates the Admin at the start, if there is none and the secret is set (SEC-013). Never changes an existing one.</summary>
public sealed class FirstAdmin(PasswordHasher passwords, TimeProvider clock, ILogger<FirstAdmin> logger)
{
    public async Task CreateIfMissingAsync(
        AppDbContext db, string? password, string referenceNumber, CancellationToken cancellationToken)
    {
        if (await db.Set<Account>().AnyAsync(account => account.Role == Account.AdminRole, cancellationToken))
        {
            return;
        }

        if (password is null)
        {
            logger.NoAdmin();
            return;
        }

        var admin = new Account
        {
            Id = Guid.CreateVersion7(),
            UserName = UserNames.Admin,
            UserNameKey = UserNames.Admin,
            PasswordHash = await passwords.HashAsync(password, cancellationToken),
            Role = Account.AdminRole,
            CreatedAt = clock.NowUtc(),
        };
        db.Set<Account>().Add(admin);
        AuditWriter.Add(db, new AuditEntry
        {
            At = clock.NowUtc(),
            Kind = AuditKinds.AdminCreated,
            Actor = AuditActors.System,
            ReferenceNumber = referenceNumber,
            AccountId = admin.Id,
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}
