using Microsoft.EntityFrameworkCore;
using OrderProcessing.Audit;
using OrderProcessing.Platform;
using OrderProcessing.Platform.Database;

namespace OrderProcessing.Accounts;

public sealed record SessionView(string AccessToken, string TokenType, DateTime EndsAt, int IdleSeconds);

/// <summary>
/// A user signs in with name and password (SEC-001, SEC-014, SEC-015). It never stops in the middle: each attempt gets
/// its result even if the caller breaks the connection, so nobody can avoid the count in this way.
/// </summary>
public sealed class SignIn(
    TransactionRunner transactions,
    PasswordHasher passwords,
    SignInLimiter limiter,
    SessionGate sessions,
    AuditWriter audit,
    TimeProvider clock,
    AppSettings settings,
    RequestInfo request)
{
    public async Task<Result<SessionView>> RunAsync(string? userName, string? password, string source)
    {
        if (Check(userName, password) is { Count: > 0 } errors)
        {
            return Refusal.InvalidInput(errors);
        }

        if (limiter.TryBegin(userName!, source) is { } wait)
        {
            return Refusal.TooManyRequests(wait);
        }

        var outcome = SignInOutcome.NotChecked;
        Guid? accountId = null;
        Result<SessionView>? opened = null;
        bool limitBegan;
        try
        {
            var account = await FindAsync(userName!);
            accountId = account?.Id;
            if (await passwords.CheckAsync(password!, account?.PasswordHash, CancellationToken.None))
            {
                opened = await OpenSessionAsync(account!.Id);
                outcome = SignInOutcome.Success;
            }
            else
            {
                outcome = SignInOutcome.Failure;
            }
        }
        finally
        {
            limitBegan = limiter.End(userName!, source, outcome);
        }

        if (opened is null)
        {
            await audit.WriteRefusalAsync(RefusedEntry(AuditKinds.SignInRefused, accountId));
        }

        if (limitBegan)
        {
            await audit.WriteRefusalAsync(RefusedEntry(AuditKinds.SignInLimitBegan, accountId));
        }

        return opened ?? Refusal.SignInFailed;
    }

    private async Task<Account?> FindAsync(string userName)
    {
        // A name that breaks the rule cannot exist. The query runs all the same, so that the answer takes the same time.
        var key = UserNames.IsAllowed(userName) ? UserNames.KeyOf(userName) : "";
        await using var db = await transactions.OpenAsync(CancellationToken.None);
        return await db.Set<Account>().AsNoTracking()
            .SingleOrDefaultAsync(account => account.UserNameKey == key, CancellationToken.None);
    }

    private Task<Result<SessionView>> OpenSessionAsync(Guid accountId) =>
        transactions.RunAsync<SessionView>(async (db, ct) =>
        {
            var (token, endsAt) = await sessions.OpenAsync(db, accountId, ct);
            AuditWriter.Add(db, new AuditEntry
            {
                At = clock.NowUtc(),
                Kind = AuditKinds.SignedIn,
                Actor = AuditActors.Account,
                ReferenceNumber = request.ReferenceNumber,
                AccountId = accountId,
            });
            await db.SaveChangesAsync(ct);
            return new SessionView(token, "Bearer", endsAt, settings.SessionIdleSeconds);
        }, CancellationToken.None);

    private AuditEntry RefusedEntry(string kind, Guid? accountId) => new()
    {
        At = clock.NowUtc(),
        Kind = kind,
        Actor = accountId is null ? AuditActors.Unknown : AuditActors.Account,
        ReferenceNumber = request.ReferenceNumber,
        AccountId = accountId,
    };

    private static List<FieldError> Check(string? userName, string? password)
    {
        var errors = new List<FieldError>();
        if (userName is null)
        {
            errors.Add(new FieldError("userName", "is missing"));
        }
        else if (!TextRules.CanBeStored(userName))
        {
            errors.Add(new FieldError("userName", "text without the character U+0000"));
        }

        if (password is null)
        {
            errors.Add(new FieldError("password", "is missing"));
        }

        return errors;
    }
}
