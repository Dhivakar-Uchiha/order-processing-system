using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class SignInLimitTests
{
    private const string SourceA = "192.0.2.1";
    private const string SourceB = "192.0.2.2";
    private const string Wrong = "another-pass-1";

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_117_Limit_for_a_user_name()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var (session, _) = await app.CustomerAsync();

        var ofKnown = await AttemptsAsync("sample.user");
        (await session.GetAsync("/api/orders")).IsOk();
        app.Clock.AdvanceSeconds(29);
        await SucceedsAsync(app, "sample.user", SourceA);
        (await session.GetAsync("/api/orders")).IsOk();

        Assert.Equal(ofKnown, await AttemptsAsync("nobody.here"));

        // 5 wrong passwords from two sources, then the right one half a second and a second later. The wait is rounded up.
        async Task<List<string>> AttemptsAsync(string userName)
        {
            var texts = new List<string>();
            foreach (var source in new[] { SourceA, SourceB, SourceA, SourceB, SourceA })
            {
                texts.Add(TokenTools.WithoutReference((await TryAsync(app, userName, Wrong, source)).IsRefused(401, "sign_in_failed")));
            }

            app.Clock.AdvanceSeconds(0.5);
            IsLimited(await TryAsync(app, userName, TestData.Password, SourceA), 30);
            app.Clock.AdvanceSeconds(0.5);
            var refused = await TryAsync(app, userName, TestData.Password, SourceA);
            IsLimited(refused, 29);
            texts.Add(TokenTools.WithoutReference(refused));
            return texts;
        }
    }

    [Theory(Timeout = Limit.Normal)]
    [InlineData('a')]
    [InlineData('b')]
    [InlineData('c')]
    [InlineData('d')]
    public async Task TC_118_Success_and_the_limit_for_a_source(char part)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        await database.AddAccountAsync("sample.user");
        await database.AddAccountAsync("other.user");
        var nextName = 0;
        switch (part)
        {
            case 'a':
                for (var round = 0; round < 2; round++)
                {
                    for (var i = 0; i < 4; i++)
                    {
                        await FailsAsync(app, "sample.user");
                    }

                    await SucceedsAsync(app, "sample.user");
                }

                break;

            case 'b':
                await FailWithNewNamesAsync(19);
                (await TryAsync(app, "sample.user", TestData.Password, SourceA, forwardedFor: "198.51.100.200")).IsOk();
                await FailWithNewNamesAsync(1);
                IsLimited(await TryAsync(app, "other.user", TestData.Password, SourceA, forwardedFor: "198.51.100.201"), 900);
                await SucceedsAsync(app, "other.user", SourceB);
                app.Clock.Advance(new TimeSpan(0, 14, 59));
                IsLimited(await TryAsync(app, "other.user", TestData.Password, SourceA), 1);
                app.Clock.AdvanceSeconds(1);
                await SucceedsAsync(app, "other.user", SourceA);
                Assert.Equal(20, (await database.AuditAsync("sign_in_refused")).Count);
                Assert.Single(await database.AuditAsync("sign_in_limit_began"));
                break;

            case 'c':
                await FailWithNewNamesAsync(1);
                app.Clock.AdvanceTo(10, 14, 0);
                await FailWithNewNamesAsync(18);
                app.Clock.AdvanceTo(10, 14, 59);
                await FailWithNewNamesAsync(1);
                app.Clock.AdvanceTo(10, 15, 0);
                IsLimited(await TryAsync(app, "sample.user", TestData.Password, SourceA), 899);
                app.Clock.AdvanceTo(10, 29, 58);
                IsLimited(await TryAsync(app, "sample.user", TestData.Password, SourceA), 1);
                app.Clock.AdvanceTo(10, 29, 59);
                await SucceedsAsync(app, "sample.user", SourceA);
                break;

            case 'd':
                await FailWithNewNamesAsync(1);
                app.Clock.AdvanceTo(10, 14, 0);
                await FailWithNewNamesAsync(18);
                app.Clock.AdvanceTo(10, 15, 1);
                await FailWithNewNamesAsync(1);
                app.Clock.AdvanceTo(10, 15, 2);
                await FailWithNewNamesAsync(1);
                app.Clock.AdvanceTo(10, 15, 3);
                IsLimited(await TryAsync(app, "sample.user", TestData.Password, SourceA), 899);
                break;
        }

        // Each one from source A with another address in the header, which must not count.
        async Task FailWithNewNamesAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                nextName++;
                (await TryAsync(app, $"nobody{nextName}", Wrong, SourceA, forwardedFor: $"198.51.100.{nextName}"))
                    .IsRefused(401, "sign_in_failed");
            }
        }
    }

    [Theory(Timeout = Limit.Normal)]
    [InlineData('a')]
    [InlineData('b')]
    [InlineData('c')]
    [InlineData('d')]
    [InlineData('e')]
    [InlineData('f')]
    public async Task TC_120_What_counts_as_a_failure(char part)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var relay = new TcpRelay(database);
        await using var app = await TestApp.StartAsync(database, options => options.ConnectionString = relay.ConnectionString);
        await database.AddAccountAsync("sample.user");
        switch (part)
        {
            case 'a':
                relay.Close();
                for (var i = 0; i < 20; i++)
                {
                    (await TryAsync(app, "sample.user", TestData.Password, SourceA)).IsRefused(503, "database_not_available");
                }

                relay.Open();
                await SucceedsAsync(app, "sample.user", SourceA);
                break;

            case 'b':
                foreach (var name in new[] { "sample.user", "Sample.User", "SAMPLE.USER", "sample.user", "Sample.User" })
                {
                    await FailsAsync(app, name);
                }

                IsLimited(await TryAsync(app, "SAMPLE.USER", TestData.Password), 30);
                break;

            case 'c':
                await ManyRightOnesAtOnceAsync(database, app);
                break;

            case 'd':
                await GuessAtOnceAsync(database, app, attempts: 30, allowed: 5);
                app.Clock.AdvanceSeconds(30);
                await GuessAtOnceAsync(database, app, attempts: 10, allowed: 1);
                break;

            case 'e':
                await FailsAsync(app, "sample.user", 5);
                for (var i = 0; i < 10; i++)
                {
                    IsLimited(await TryAsync(app, "sample.user", TestData.Password), 30);
                }

                Assert.Equal(5, (await database.AuditAsync("sign_in_refused")).Count);
                Assert.Single(await database.AuditAsync("sign_in_limit_began"));
                break;

            case 'f':
                await BreakOffAsync(database, app);
                app.Clock.AdvanceSeconds(1);
                IsLimited(await TryAsync(app, "sample.user", TestData.Password), 29);
                app.Clock.AdvanceSeconds(29);
                await SucceedsAsync(app, "sample.user");
                break;
        }
    }

    [Theory(Timeout = Limit.Normal)]
    [InlineData('a')]
    [InlineData('b')]
    [InlineData('c')]
    [InlineData('d')]
    [InlineData('e')]
    [InlineData('f')]
    public async Task TC_128_The_limit_for_a_user_name_goes_on_and_ends_by_itself(char part)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        await database.AddAccountAsync("sample.user");
        switch (part)
        {
            case 'a':
                await FailsAsync(app, "sample.user", 5);
                app.Clock.AdvanceSeconds(30);
                await FailsAsync(app, "sample.user");
                app.Clock.AdvanceSeconds(1);
                IsLimited(await TryAsync(app, "sample.user", TestData.Password), 29);
                app.Clock.AdvanceSeconds(29);
                await SucceedsAsync(app, "sample.user");
                app.Clock.AdvanceSeconds(1);
                await FailsAsync(app, "sample.user");
                app.Clock.AdvanceSeconds(1);
                await SucceedsAsync(app, "sample.user");
                break;

            case 'b':
                await FailsAsync(app, "sample.user", 5);
                app.Clock.AdvanceTo(10, 15, 1);
                await FailsAsync(app, "sample.user");
                app.Clock.AdvanceSeconds(1);
                await FailsAsync(app, "sample.user");
                break;

            case 'c':
                await FailsAsync(app, "sample.user", 4);
                app.Clock.AdvanceTo(10, 14, 59);
                await FailsAsync(app, "sample.user");
                app.Clock.AdvanceSeconds(1);
                IsLimited(await TryAsync(app, "sample.user", TestData.Password), 29);
                break;

            case 'd':
                await FailsAsync(app, "sample.user");
                app.Clock.AdvanceTo(10, 14, 0);
                await FailsAsync(app, "sample.user", 3);
                app.Clock.AdvanceTo(10, 15, 1);
                await FailsAsync(app, "sample.user");
                app.Clock.AdvanceTo(10, 15, 2);
                await FailsAsync(app, "sample.user");
                app.Clock.AdvanceTo(10, 15, 3);
                IsLimited(await TryAsync(app, "sample.user", TestData.Password), 29);
                break;

            case 'e':
                await FailsAsync(app, "sample.user", 5);
                app.Clock.AdvanceTo(10, 10, 0);
                await FailsAsync(app, "sample.user");
                app.Clock.AdvanceTo(10, 15, 30);
                await FailsAsync(app, "sample.user");
                app.Clock.AdvanceTo(10, 15, 31);
                IsLimited(await TryAsync(app, "sample.user", TestData.Password), 29);
                Assert.Equal(7, (await database.AuditAsync("sign_in_refused")).Count);
                Assert.Single(await database.AuditAsync("sign_in_limit_began"));
                break;

            case 'f':
                await FailsAsync(app, "sample.user", 5);
                app.Clock.MoveClockOnly(TimeSpan.FromSeconds(-100));
                app.Clock.AdvanceSeconds(29);
                IsLimited(await TryAsync(app, "sample.user", TestData.Password), 1);
                app.Clock.AdvanceSeconds(1);
                await SucceedsAsync(app, "sample.user");
                break;
        }
    }

    [Theory(Timeout = Limit.Normal)]
    [InlineData('a')]
    [InlineData('b')]
    [InlineData('c')]
    [InlineData('d')]
    [InlineData('e')]
    public async Task TC_134_Limit_for_successful_sign_ins(char part)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var relay = new TcpRelay(database);
        await using var app = await TestApp.StartAsync(database, options =>
        {
            options.ConnectionString = relay.ConnectionString;
            if (part is 'd' or 'e')
            {
                options.Settings["SignInsPerUserName"] = part == 'd' ? "3" : "1";
            }
        });
        await database.AddAccountAsync("sample.user");
        await database.AddAccountAsync("other.user");
        switch (part)
        {
            case 'a':
                var session = await app.Visitor.From(SourceA).SignInAsync("sample.user");
                for (var i = 2; i <= 10; i++)
                {
                    app.Clock.AdvanceSeconds(1);
                    await SucceedsAsync(app, i % 2 == 0 ? "Sample.User" : "sample.user", i % 2 == 0 ? SourceA : SourceB);
                }

                IsLimited(await TryAsync(app, "sample.user", TestData.Password, SourceA), 891);
                IsLimited(await TryAsync(app, "SAMPLE.USER", TestData.Password, SourceB), 891);
                // A wrong password is refused in the same way, and is not checked.
                IsLimited(await TryAsync(app, "sample.user", Wrong), 891);
                (await session.GetAsync("/api/orders")).IsOk();
                await SucceedsAsync(app, "other.user");
                Assert.Empty(await database.AuditAsync("sign_in_refused"));
                Assert.Single(await database.AuditAsync("sign_in_limit_began"));
                Assert.Equal(11, await database.CountAsync("sessions"));
                break;

            case 'b':
                for (var i = 0; i < 10; i++)
                {
                    await SucceedsAsync(app, "sample.user");
                }

                // Attempts during the limit do not make it longer.
                app.Clock.Advance(new TimeSpan(0, 14, 59));
                IsLimited(await TryAsync(app, "sample.user", TestData.Password), 1);
                app.Clock.AdvanceSeconds(1);
                await SucceedsAsync(app, "sample.user");
                break;

            case 'c':
                // The 15 minutes move on with the time, and failures count on their own.
                await SucceedsAsync(app, "sample.user");
                app.Clock.AdvanceTo(10, 14, 0);
                for (var i = 0; i < 8; i++)
                {
                    await SucceedsAsync(app, "sample.user");
                }

                await FailsAsync(app, "sample.user", 4);
                await SucceedsAsync(app, "sample.user");
                app.Clock.AdvanceTo(10, 15, 1);
                await FailsAsync(app, "sample.user", 4);
                await SucceedsAsync(app, "sample.user");
                app.Clock.AdvanceTo(10, 15, 2);
                IsLimited(await TryAsync(app, "sample.user", TestData.Password), 838);
                break;

            case 'd':
                List<Task<Answer>> attempts;
                await using (var hold = await Hold.TableAsync(database, "accounts"))
                {
                    attempts = [.. Enumerable.Range(0, 10).Select(_ => TryAsync(app, "sample.user", TestData.Password))];
                    await TestApp.UntilAsync(() => attempts.Count(attempt => attempt.IsCompleted) == 7, "7 of 10 sign-ins are refused", 4);
                    await hold.WaitForAsync(3);
                }

                var answers = await Task.WhenAll(attempts);
                Assert.Equal((3, 7), (answers.Count(answer => answer.Status == 200), answers.Count(answer => answer.Status == 429)));
                Assert.Equal(3, await database.CountAsync("sessions"));
                IsLimited(await TryAsync(app, "sample.user", TestData.Password), 900);
                break;

            case 'e':
                // A sign-in that could not be finished is no success.
                relay.Close();
                (await TryAsync(app, "sample.user", TestData.Password)).IsRefused(503, "database_not_available");
                relay.Open();

                // Here the password was right, and only the session could not be saved.
                await database.RefuseAuditAsync();
                (await TryAsync(app, "sample.user", TestData.Password)).IsRefused(500, "unexpected_failure");
                await database.AllowAuditAsync();
                await SucceedsAsync(app, "sample.user");
                IsLimited(await TryAsync(app, "sample.user", TestData.Password), 900);
                break;
        }
    }

    /// <summary>21 right sign-ins of different names from one source: 20 of them may run at once.</summary>
    private static async Task ManyRightOnesAtOnceAsync(TestDatabase database, TestApp app)
    {
        for (var i = 1; i <= 21; i++)
        {
            await database.AddAccountAsync($"sample.user{i}");
        }

        List<Task<(int Number, Answer Answer)>> attempts;
        int refused;
        await using (var hold = await Hold.TableAsync(database, "accounts"))
        {
            attempts = [.. Enumerable.Range(1, 21).Select(NumberedAsync)];
            await hold.WaitForAsync(20);
            var first = await await Task.WhenAny(attempts);
            IsLimited(first.Answer, 1);
            refused = first.Number;
            Assert.Equal(20, attempts.Count(attempt => !attempt.IsCompleted));
        }

        foreach (var (number, answer) in await Task.WhenAll(attempts))
        {
            if (number != refused)
            {
                answer.IsOk();
            }
        }

        await SucceedsAsync(app, $"sample.user{refused}", SourceA);
        Assert.Empty(await database.AuditAsync("sign_in_limit_began"));

        async Task<(int, Answer)> NumberedAsync(int number) =>
            (number, await TryAsync(app, $"sample.user{number}", TestData.Password, SourceA));
    }

    /// <summary>Many wrong passwords for one name at the same moment: only the allowed number may reach the account.</summary>
    private static async Task GuessAtOnceAsync(TestDatabase database, TestApp app, int attempts, int allowed)
    {
        List<Task<Answer>> guesses;
        await using (var hold = await Hold.TableAsync(database, "accounts"))
        {
            guesses = [.. Enumerable.Range(0, attempts).Select(_ => TryAsync(app, "sample.user", Wrong))];
            await TestApp.UntilAsync(() => guesses.Count(guess => guess.IsCompleted) == attempts - allowed, "the other guesses are refused", 4);
            await hold.WaitForAsync(allowed);
            foreach (var guess in guesses.Where(guess => guess.IsCompleted))
            {
                IsLimited(await guess, 1);
            }
        }

        var answers = await Task.WhenAll(guesses);
        Assert.Equal(allowed, answers.Count(answer => answer.Status == 401));
        Assert.Equal(attempts - allowed, answers.Count(answer => answer.Status == 429));
    }

    /// <summary>5 wrong passwords wait for the account. The caller breaks all connections before there is an answer.</summary>
    private static async Task BreakOffAsync(TestDatabase database, TestApp app)
    {
        using var breaks = new CancellationTokenSource();
        await using (var hold = await Hold.TableAsync(database, "accounts"))
        {
            var guesses = Enumerable.Range(0, 5).Select(_ => app.Visitor.SendRawAsync(
                HttpMethod.Post, "/api/sessions", Caller.ContentOf(new { userName = "sample.user", password = Wrong }), null, breaks.Token)).ToList();
            await hold.WaitForAsync(5);
            await breaks.CancelAsync();
            foreach (var guess in guesses)
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => guess);
            }
        }

        await TestApp.UntilAsync(async () => (await database.AuditAsync("sign_in_refused")).Count == 5, "5 refused sign-ins are in the audit log");
    }

    private static Task<Answer> TryAsync(
        TestApp app, string userName, string password, string source = SourceA, string? forwardedFor = null) =>
        app.Visitor.From(source).PostAsync("/api/sessions", new { userName, password },
            forwardedFor is null ? [] : [("X-Forwarded-For", forwardedFor)]);

    private static async Task FailsAsync(TestApp app, string userName, int times = 1)
    {
        for (var i = 0; i < times; i++)
        {
            (await TryAsync(app, userName, Wrong)).IsRefused(401, "sign_in_failed");
        }
    }

    private static async Task SucceedsAsync(TestApp app, string userName, string source = SourceA) =>
        (await TryAsync(app, userName, TestData.Password, source)).IsOk();

    private static void IsLimited(Answer answer, int secondsToWait)
    {
        answer.IsRefused(429, "too_many_requests");
        Assert.Equal(secondsToWait, answer.RetryAfter);
    }
}
