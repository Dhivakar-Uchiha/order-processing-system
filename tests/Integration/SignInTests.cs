using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using OrderProcessing.Accounts;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class SignInTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_087_Sign_in()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        await database.AddAccountAsync("sample.user");

        var signedIn = (await app.Visitor.TrySignInAsync("sample.user")).IsOk();
        Assert.Equal(["accessToken", "tokenType", "endsAt", "idleSeconds"], Answer.FieldsOf(signedIn.Json));
        Assert.Equal("Bearer", signedIn.Json.GetProperty("tokenType").GetString());
        Assert.Equal("2027-01-04T11:00:00Z", signedIn.Json.GetProperty("endsAt").GetString());
        Assert.Equal(300, signedIn.Json.GetProperty("idleSeconds").GetInt32());

        var refused = (await app.Visitor.TrySignInAsync("sample.user", "another-pass-1")).IsRefused(401, "sign_in_failed");
        Assert.False(refused.Json.TryGetProperty("accessToken", out _));
        Assert.Equal(1, await database.CountAsync("sessions"));

        (await app.Visitor.WithToken(signedIn.Json.GetProperty("accessToken").GetString()).GetAsync("/api/orders")).IsOk();
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_106_Stored_passwords()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        const string Secret = "same-secret-42";
        var first = (await app.Visitor.SignUpAsync("first.user", Secret)).IsCreated().Id;
        var second = (await app.Visitor.SignUpAsync("second.user", Secret)).IsCreated().Id;

        var rows = await database.QueryAsync("SELECT password_hash, a::text AS everything FROM accounts a");
        var hashes = rows.Select(row => (string)row["password_hash"]!).ToList();
        Assert.Equal(2, hashes.Distinct().Count());
        Assert.All(hashes, hash =>
        {
            Assert.StartsWith("$argon2id$v=19$m=19456,t=2,p=1$", hash, StringComparison.Ordinal);
            Assert.Equal(16, Convert.FromBase64String(hash.Split('$')[4]).Length);
        });
        Assert.NotEqual(hashes[0].Split('$')[4], hashes[1].Split('$')[4]);
        Assert.All(rows, row => Assert.DoesNotContain(Secret, (string)row["everything"]!, StringComparison.Ordinal));

        var old = await AddSessionAsync(database, first, app.Clock.UtcNow - new TimeSpan(8, 0, 1));
        var younger = await AddSessionAsync(database, first, app.Clock.UtcNow - new TimeSpan(7, 59, 59));
        var oldOfSecond = await AddSessionAsync(database, second, app.Clock.UtcNow - new TimeSpan(8, 0, 1));

        var token = (await app.Visitor.SignInAsync("first.user", Secret)).Token!;

        var stored = (await database.QueryAsync("SELECT number_hash FROM sessions")).Select(row => Convert.ToHexString((byte[])row["number_hash"]!)).ToList();
        var number = TokenTools.SessionNumberOf(token);
        string[] expected = [younger, oldOfSecond, Convert.ToHexString(SHA256.HashData(number))];
        Assert.Equal(expected.Order(), stored.Order());
        Assert.DoesNotContain(old, stored);
        Assert.DoesNotContain(Convert.ToHexString(number), stored);
    }

    private static async Task<string> AddSessionAsync(TestDatabase database, Guid account, DateTime createdAt)
    {
        var hash = RandomNumberGenerator.GetBytes(32);
        await database.ExecuteAsync(
            "INSERT INTO sessions (number_hash, account_id, created_at, last_request_at) VALUES ($1, $2, $3, $3)", hash, account, createdAt);
        return Convert.ToHexString(hash);
    }
}

[Collection(nameof(Alone))]
public sealed class SignInTimeTests(ITestOutputHelper output)
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_122_Same_answer_for_unknown_name_and_wrong_password()
    {
        const int Attempts = 7;
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        for (var i = 0; i <= Attempts; i++)
        {
            await database.AddAccountAsync($"known.user{i}");
        }

        // One pair before the measurement, because the first requests of a program are slower.
        await TimedAsync(app, "known.user0");
        await TimedAsync(app, "other.user0");

        var hasher = app.Services.GetRequiredService<PasswordHasher>();
        List<double> known = [], unknown = [], hash = [];
        for (var i = 1; i <= Attempts; i++)
        {
            var (ofKnown, knownMs) = await TimedAsync(app, $"known.user{i}");
            var (ofUnknown, unknownMs) = await TimedAsync(app, $"other.user{i}");
            known.Add(knownMs);
            unknown.Add(unknownMs);
            var watch = Stopwatch.StartNew();
            await hasher.HashAsync("another-pass-1", CancellationToken.None);
            hash.Add(watch.Elapsed.TotalMilliseconds);

            ofKnown.IsRefused(401, "sign_in_failed");
            ofUnknown.IsRefused(401, "sign_in_failed");
            Assert.Equal(TokenTools.WithoutReference(ofKnown), TokenTools.WithoutReference(ofUnknown));
            Assert.Equal(HeadersOf(ofKnown), HeadersOf(ofUnknown));
        }

        var (ofKnownName, ofUnknownName, ofHash) = (MiddleOf(known), MiddleOf(unknown), MiddleOf(hash));
        var times = string.Create(CultureInfo.InvariantCulture,
            $"Middle time: known name {ofKnownName:F1} ms, unknown name {ofUnknownName:F1} ms, one hash {ofHash:F1} ms");
        output.WriteLine(times);
        Assert.True(ofUnknownName >= ofKnownName / 2, times);

        // With a slow database the hash is less than half of the whole time, and the check above could stay green without it.
        // So the unknown name may also not be faster by more than half a hash.
        Assert.True(ofKnownName - ofUnknownName < ofHash / 2, times);
    }

    private static double MiddleOf(List<double> times) => times.Order().ElementAt(times.Count / 2);

    private static async Task<(Answer Answer, double Milliseconds)> TimedAsync(TestApp app, string userName)
    {
        var watch = Stopwatch.StartNew();
        var answer = await app.Visitor.TrySignInAsync(userName, "another-pass-1");
        return (answer, watch.Elapsed.TotalMilliseconds);
    }

    private static IEnumerable<string> HeadersOf(Answer answer) =>
        answer.Response.Headers.Concat(answer.Response.Content.Headers)
            .Where(header => header.Key is not ("Date" or "X-Reference-Number"))
            .Select(header => $"{header.Key}: {string.Join(',', header.Value)}").Order();
}
