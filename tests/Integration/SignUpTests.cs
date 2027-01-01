using Npgsql;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class SignUpTests
{
    private const string SourceA = "192.0.2.1";
    private const string SourceB = "192.0.2.2";

    private static int _address;

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_103_Sign_up()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);

        var created = (await app.Visitor.SignUpAsync("sample.user", "twelve-chars")).IsCreated();
        Assert.Equal(["id", "userName"], Answer.FieldsOf(created.Json));
        Assert.Equal("sample.user", created.Json.GetProperty("userName").GetString());
        (await app.Visitor.TrySignInAsync("sample.user", "twelve-chars")).IsOk();
        (await app.Visitor.SignUpAsync("sample.user", "other-password")).IsRefused(409, "user_name_taken");

        var account = Assert.Single(await database.QueryAsync("SELECT id, role FROM accounts"));
        Assert.Equal((created.Id, "Customer"), ((Guid)account["id"]!, (string)account["role"]!));
        (await app.Visitor.TrySignInAsync("sample.user", "twelve-chars")).IsOk();
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_104_Two_sign_ups_with_one_name()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var gate = new Gate();
        var commits = 0;
        var firstConnection = 0;
        app.Faults.BeforeCommit = connection =>
        {
            if (Interlocked.Increment(ref commits) > 1)
            {
                return Task.CompletedTask;
            }

            firstConnection = ((NpgsqlConnection)connection).ProcessID;
            return gate.StopHereAsync();
        };

        var first = app.Visitor.SignUpAsync("sample.user");
        await gate.ReachedAsync();
        var second = app.Visitor.SignUpAsync("Sample.User");
        await Hold.WaitUntilBlockedAsync(database, firstConnection, 1);
        gate.Open();

        (await first).IsCreated();
        (await second).IsRefused(409, "user_name_taken");
        Assert.Equal("sample.user", Assert.Single(await database.QueryAsync("SELECT user_name FROM accounts"))["user_name"]);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_105_Length_of_the_password()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        string Password(int length) => new string('x', length - 1) + "1";

        foreach (var (length, name) in new[] { (11, "user.11"), (129, "user.129") })
        {
            var refused = (await app.Visitor.SignUpAsync(name, Password(length))).IsInvalid("password");
            Assert.Equal("12 to 128 characters", refused.RuleOf("password"));
        }

        foreach (var (length, name) in new[] { (12, "user.12"), (128, "user.128") })
        {
            (await app.Visitor.SignUpAsync(name, Password(length))).IsCreated();
            (await app.Visitor.TrySignInAsync(name, Password(length))).IsOk();
        }

        (await app.Visitor.TrySignInAsync("user.128", Password(128)[..127] + "2")).IsRefused(401, "sign_in_failed");
        Assert.Equal(2, await database.CountAsync("accounts"));
    }

    [Theory(Timeout = Limit.Normal)]
    [InlineData('a')]
    [InlineData('b')]
    public async Task TC_119_Sign_ups_from_one_source(char part)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var number = 0;
        if (part == 'a')
        {
            (await SignUpAsync(app, "sample.user", SourceA)).IsCreated();
            (await SignUpAsync(app, "sample.user", SourceA)).IsRefused(409, "user_name_taken");
            (await SignUpAsync(app, "short.password", SourceA, "short")).IsInvalid("password");
            (await app.Visitor.From(SourceA).PostAsync("/api/accounts", "{ not readable", Forwarded())).IsRefused(400, "invalid_input");
            await SignUpFreeNamesAsync(6);
            Assert.Equal(7, await database.CountAsync("accounts"));

            var refused = (await SignUpAsync(app, "late.user", SourceA)).IsRefused(429, "too_many_requests");
            Assert.Equal(900, refused.RetryAfter);
            Assert.Equal(7, await database.CountAsync("accounts"));
            (await SignUpAsync(app, "user.of.b", SourceB)).IsCreated();

            app.Clock.Advance(TimeSpan.FromMinutes(15));
            (await SignUpAsync(app, "late.user", SourceA)).IsCreated();
        }
        else
        {
            await SignUpFreeNamesAsync(1);
            app.Clock.AdvanceTo(10, 14, 0);
            await SignUpFreeNamesAsync(8);
            app.Clock.AdvanceTo(10, 15, 1);
            await SignUpFreeNamesAsync(2);
            app.Clock.AdvanceTo(10, 15, 2);
            (await SignUpAsync(app, "late.user", SourceA)).IsRefused(429, "too_many_requests");
            Assert.Equal(11, await database.CountAsync("accounts"));
        }

        async Task SignUpFreeNamesAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                (await SignUpAsync(app, $"free.user{++number}", SourceA)).IsCreated();
            }
        }
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task All_addresses_of_one_IPv6_network_are_one_source()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        for (var n = 1; n <= 10; n++)
        {
            (await SignUpAsync(app, $"free.user{n}", $"2001:db8:0:1::{n}")).IsCreated();
        }

        (await SignUpAsync(app, "late.user", "2001:db8:0:1:ffff::1")).IsRefused(429, "too_many_requests");
        (await SignUpAsync(app, "late.user", "2001:db8:0:2::1")).IsCreated();
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_121_User_names()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        await database.AddAccountAsync("sample.user");

        foreach (var name in new[] { "ab", new string('a', 51), "with space", "sample.üser", "other.user\n" })
        {
            Assert.Contains("3 to 50 characters", (await app.Visitor.SignUpAsync(name)).IsInvalid("userName").RuleOf("userName"), StringComparison.Ordinal);
        }

        foreach (var name in new[] { "abc", new string('a', 50), "a.b-c_9" })
        {
            (await app.Visitor.SignUpAsync(name)).IsCreated();
        }

        (await app.Visitor.SignUpAsync("Sample.User")).IsRefused(409, "user_name_taken");
        (await app.Visitor.TrySignInAsync("SAMPLE.USER")).IsOk();
        Assert.Equal(4, await database.CountAsync("accounts"));
    }

    /// <summary>Each request names another address in this header, which must not count.</summary>
    private static (string, string) Forwarded() => ("X-Forwarded-For", $"198.51.100.{Interlocked.Increment(ref _address) % 250}");

    private static Task<Answer> SignUpAsync(TestApp app, string userName, string source, string password = TestData.Password) =>
        app.Visitor.From(source).PostAsync("/api/accounts", new { userName, password }, Forwarded());
}
