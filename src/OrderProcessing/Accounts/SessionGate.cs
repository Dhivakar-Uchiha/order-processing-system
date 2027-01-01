using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OrderProcessing.Platform;
using OrderProcessing.Platform.Database;

namespace OrderProcessing.Accounts;

/// <summary>
/// Opens, extends and removes sessions (SEC-012). The token is signed and carries the number of the session; the
/// record in the database decides whether the session is still open (D-004).
/// </summary>
public sealed class SessionGate(TransactionRunner transactions, TimeProvider clock, AppSettings settings, SigningKey signingKey)
{
    public const string Issuer = "order-processing";
    public const string Audience = "order-processing-api";
    public const string SessionNumberClaim = "sid";

    private const int NumberLength = 32;

    /// <summary>The outer border of every token: the highest value that SessionMaxSeconds allows.</summary>
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(8);

    private static readonly JsonWebTokenHandler Tokens = new() { SetDefaultTimesOnTokenCreation = false };

    /// <summary>A new session in the transaction of the caller. The role does not stand in the token.</summary>
    public async Task<(string Token, DateTime EndsAt)> OpenAsync(AppDbContext db, Guid accountId, CancellationToken cancellationToken)
    {
        var now = clock.NowUtc();
        await RemoveOldOnesAsync(db, accountId, now, cancellationToken);

        var number = RandomNumberGenerator.GetBytes(NumberLength);
        db.Set<Session>().Add(new Session
        {
            NumberHash = SHA256.HashData(number),
            AccountId = accountId,
            CreatedAt = now,
            LastRequestAt = now,
        });
        await db.SaveChangesAsync(cancellationToken);

        var token = Tokens.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Audience,
            IssuedAt = now,
            Expires = now + TokenLifetime,
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, accountId.ToString()),
                new Claim(SessionNumberClaim, Base64Url.EncodeToString(number)),
            ]),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(signingKey.Value), SecurityAlgorithms.HmacSha256),
        });
        return (token, now.AddSeconds(settings.SessionMaxSeconds));
    }

    /// <summary>
    /// Extends the session if it is still open and gives the stored role, or null if it has ended. One statement does
    /// both, so a late request can never open an ended session again, and a late older one never moves the time back.
    /// </summary>
    public async Task<string?> EnterAsync(Guid accountId, string number, CancellationToken cancellationToken)
    {
        if (HashOf(number) is not { } hash)
        {
            return null;
        }

        var now = clock.NowUtc();
        var idleBorder = now.AddSeconds(-settings.SessionIdleSeconds);
        var longestBorder = now.AddSeconds(-settings.SessionMaxSeconds);

        await using var db = await transactions.OpenAsync(cancellationToken);
        var roles = await db.Database.SqlQuery<string>(
            $"""
             UPDATE sessions s SET last_request_at = GREATEST(s.last_request_at, {now}) FROM accounts a
             WHERE s.number_hash = {hash} AND a.id = s.account_id AND a.id = {accountId}
               AND s.last_request_at > {idleBorder} AND s.created_at > {longestBorder}
             RETURNING a.role AS "Value"
             """).ToListAsync(cancellationToken);
        return roles.SingleOrDefault();
    }

    /// <summary>At the start: removes what had ended under the times of the start before, so that longer times do not open it again.</summary>
    public Task<int> RemoveEndedAsync(AppDbContext db, TimeSpan idle, TimeSpan longest, CancellationToken cancellationToken)
    {
        var now = clock.NowUtc();
        var idleBorder = now - idle;
        var longestBorder = now - longest;
        return db.Database.ExecuteSqlAsync(
            $"""
             WITH ended AS (
               SELECT number_hash FROM sessions
               WHERE last_request_at <= {idleBorder} OR created_at <= {longestBorder}
               ORDER BY number_hash FOR UPDATE
             )
             DELETE FROM sessions s USING ended WHERE s.number_hash = ended.number_hash
             """, cancellationToken);
    }

    /// <summary>The rows are locked in the order of their key, so two sign-ins of one account never wait in a circle (BR-018).</summary>
    private static Task<int> RemoveOldOnesAsync(AppDbContext db, Guid accountId, DateTime now, CancellationToken cancellationToken)
    {
        var border = now - TokenLifetime;
        return db.Database.ExecuteSqlAsync(
            $"""
             WITH ended AS (
               SELECT number_hash FROM sessions
               WHERE account_id = {accountId} AND created_at <= {border}
               ORDER BY number_hash FOR UPDATE
             )
             DELETE FROM sessions s USING ended WHERE s.number_hash = ended.number_hash
             """, cancellationToken);
    }

    private static byte[]? HashOf(string number)
    {
        Span<byte> bytes = stackalloc byte[NumberLength];
        return Base64Url.IsValid(number, out var length) && length == NumberLength
            && Base64Url.TryDecodeFromChars(number, bytes, out _)
            ? SHA256.HashData(bytes)
            : null;
    }
}
