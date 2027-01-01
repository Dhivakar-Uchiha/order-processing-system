using OrderProcessing.Audit;
using OrderProcessing.Platform;
using OrderProcessing.Platform.Database;

namespace OrderProcessing.Accounts;

public sealed record AccountView(Guid Id, string UserName);

/// <summary>A visitor gets an account. It always has the role Customer (SEC-010).</summary>
public sealed class SignUp(TransactionRunner transactions, PasswordHasher passwords, TimeProvider clock, RequestInfo request)
{
    public async Task<Result<AccountView>> RunAsync(string? userName, string? password, CancellationToken cancellationToken)
    {
        if (Check(userName, password) is { Count: > 0 } errors)
        {
            return Refusal.InvalidInput(errors);
        }

        // The name of the Admin is refused like a taken one, whether the Admin exists or not (SEC-013).
        var key = UserNames.KeyOf(userName!);
        if (key == UserNames.Admin)
        {
            return Refusal.UserNameTaken;
        }

        var account = new Account
        {
            Id = Guid.CreateVersion7(),
            UserName = userName!,
            UserNameKey = key,
            PasswordHash = await passwords.HashAsync(password!, cancellationToken),
            Role = Account.CustomerRole,
            CreatedAt = clock.NowUtc(),
        };

        try
        {
            return await transactions.RunAsync<AccountView>(async (db, ct) =>
            {
                db.Set<Account>().Add(account);
                await db.SaveChangesAsync(ct);
                AuditWriter.Add(db, new AuditEntry
                {
                    At = clock.NowUtc(),
                    Kind = AuditKinds.SignedUp,
                    Actor = AuditActors.Account,
                    ReferenceNumber = request.ReferenceNumber,
                    AccountId = account.Id,
                });
                await db.SaveChangesAsync(ct);
                return new AccountView(account.Id, account.UserName);
            }, cancellationToken);
        }
        catch (Exception failure) when (DatabaseFailures.IsUniqueViolation(failure, AccountTable.UniqueUserName))
        {
            return Refusal.UserNameTaken;
        }
    }

    private static List<FieldError> Check(string? userName, string? password)
    {
        var errors = new List<FieldError>();
        if (userName is null)
        {
            errors.Add(new FieldError("userName", "is missing"));
        }
        else if (!UserNames.IsAllowed(userName))
        {
            errors.Add(new FieldError("userName", UserNames.Rule));
        }

        if (password is null)
        {
            errors.Add(new FieldError("password", "is missing"));
        }
        else if (!AppSettings.IsPasswordLengthAllowed(password))
        {
            errors.Add(new FieldError("password", $"{AppSettings.PasswordMinLength} to {AppSettings.PasswordMaxLength} characters"));
        }

        return errors;
    }
}
