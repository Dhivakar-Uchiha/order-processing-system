using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class SessionTests
{
    [Theory(Timeout = Limit.Normal)]
    [InlineData("default")]
    [InlineData("10 seconds")]
    [InlineData("refused for its content")]
    public async Task TC_107_End_without_a_request(string part)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(
            database, options => options.Settings["SessionIdleSeconds"] = part == "10 seconds" ? "10" : "");
        var (customer, _) = await app.CustomerAsync();
        switch (part)
        {
            case "default":
                await IsOpenAfterAsync(0);
                await IsOpenAfterAsync(299);
                await IsOpenAfterAsync(299);
                await HasEndedAfterAsync(301);
                break;

            case "10 seconds":
                await IsOpenAfterAsync(0);
                await IsOpenAfterAsync(9);
                await HasEndedAfterAsync(11);
                break;

            case "refused for its content":
                await IsOpenAfterAsync(0);
                app.Clock.AdvanceSeconds(299);
                (await customer.GetAsync("/api/orders?page=0")).IsInvalid("page");
                await IsOpenAfterAsync(299);
                break;
        }

        async Task IsOpenAfterAsync(int seconds)
        {
            app.Clock.AdvanceSeconds(seconds);
            (await customer.GetAsync("/api/orders")).IsOk();
        }

        async Task HasEndedAfterAsync(int seconds)
        {
            app.Clock.AdvanceSeconds(seconds);
            (await customer.GetAsync("/api/orders")).IsRefused(401, "not_signed_in");
        }
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_108_End_after_60_minutes()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var (customer, _) = await app.CustomerAsync();
        for (var minute = 1; minute <= 59; minute++)
        {
            app.Clock.AdvanceTo(10, minute, 0);
            (await customer.GetAsync("/api/orders")).IsOk();
        }

        app.Clock.AdvanceTo(10, 59, 59);
        (await customer.GetAsync("/api/orders")).IsOk();
        app.Clock.AdvanceTo(11, 0, 1);
        (await customer.GetAsync("/api/orders")).IsRefused(401, "not_signed_in");
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_109_A_request_refused_by_the_limit_does_not_extend()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var (customer, _) = await app.CustomerAsync();
        app.Clock.AdvanceTo(10, 0, 20);
        await RequestLimitTests.InGroupsAsync(119, async _ => (await customer.GetAsync("/api/orders")).IsOk());

        app.Clock.AdvanceTo(10, 1, 0);
        (await customer.GetAsync("/api/orders")).IsOk();
        app.Clock.AdvanceTo(10, 1, 10);
        (await customer.GetAsync("/api/orders")).IsRefused(429, "too_many_requests");
        app.Clock.AdvanceTo(10, 6, 5);
        (await customer.GetAsync("/api/orders")).IsRefused(401, "not_signed_in");
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_110_a_Restart_and_another_instance()
    {
        await using var database = await TestDatabase.CreateAsync();
        var clock = new TestClock();
        string? token;
        await using (var first = await TestApp.StartAsync(database, options => options.Clock = clock))
        {
            token = (await first.CustomerAsync()).Caller.Token;
            await using var second = await TestApp.StartAsync(database, options => options.Clock = clock);
            clock.AdvanceSeconds(60);
            (await second.Visitor.WithToken(token).GetAsync("/api/orders")).IsOk();
        }

        clock.AdvanceSeconds(60);
        await using var again = await TestApp.StartAsync(database, options => options.Clock = clock);
        (await again.Visitor.WithToken(token).GetAsync("/api/orders")).IsOk();
    }

    /// <summary>All times are seconds after the sign-in at 10:00:00.</summary>
    public static TheoryData<string, int[], int, string, string, int[], int> Restarts => new()
    {
        { "b", [], 60, "SessionIdleSeconds", "30", [60], 401 },
        { "c", [], At(7), "SessionIdleSeconds", "3600", [At(8)], 401 },
        { "d", [], At(2), "SessionIdleSeconds", "3600", [At(8)], 200 },
        { "e", [.. EveryFourMinutesUntil(56), At(59)], At(61), "SessionMaxSeconds", "28800", [At(62)], 401 },
        { "f", [.. EveryFourMinutesUntil(36), At(39)], At(40), "SessionMaxSeconds", "1800", [At(41)], 401 },
        { "g", [.. EveryFourMinutesUntil(56), At(58)], At(59), "SessionMaxSeconds", "28800", [At(60), At(62)], 200 },
    };

    [Theory(Timeout = Limit.Normal)]
    [MemberData(nameof(Restarts))]
    public async Task TC_110_Restart_with_other_times(
        string part, int[] requestsBefore, int restartAt, string setting, string value, int[] requestsAfter, int expected)
    {
        await using var database = await TestDatabase.CreateAsync();
        var clock = new TestClock();
        string? token;
        await using (var app = await TestApp.StartAsync(database, options => options.Clock = clock))
        {
            var (customer, _) = await app.CustomerAsync();
            token = customer.Token;
            foreach (var time in requestsBefore)
            {
                MoveTo(time);
                (await customer.GetAsync("/api/orders")).IsOk();
            }
        }

        MoveTo(restartAt);
        await using var again = await TestApp.StartAsync(database, options =>
        {
            options.Clock = clock;
            options.Settings[setting] = value;
        });
        foreach (var time in requestsAfter)
        {
            MoveTo(time);
            var answer = await again.Visitor.WithToken(token).GetAsync("/api/orders");
            Assert.True(answer.Status == expected, $"Part {part}: {answer.Status} {answer.Text}");
        }

        void MoveTo(int seconds) => clock.Advance(TestClock.TenOClock.AddSeconds(seconds) - clock.GetUtcNow());
    }

    /// <summary>The second start ends the session by its shorter time. That must still be so at the third one (SEC-012).</summary>
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_110_h_Two_restarts_with_other_times()
    {
        await using var database = await TestDatabase.CreateAsync();
        var clock = new TestClock();
        string? token;
        await using (var first = await TestApp.StartAsync(database, options => options.Clock = clock))
        {
            token = (await first.CustomerAsync()).Caller.Token;
        }

        clock.AdvanceSeconds(10);
        await using (await StartAsync("60"))
        {
        }

        clock.AdvanceSeconds(90);
        await using var last = await StartAsync("3600");
        (await last.Visitor.WithToken(token).GetAsync("/api/orders")).IsRefused(401, "not_signed_in");

        Task<TestApp> StartAsync(string idleSeconds) => TestApp.StartAsync(database, options =>
        {
            options.Clock = clock;
            options.Settings["SessionIdleSeconds"] = idleSeconds;
        });
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_111_Several_sessions_and_two_requests_of_one_session()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var (first, _) = await app.CustomerAsync();
        var second = await app.Visitor.SignInAsync("sample.user");
        for (var i = 0; i < 3; i++)
        {
            app.Clock.Advance(TimeSpan.FromMinutes(4));
            (await first.GetAsync("/api/orders")).IsOk();
        }

        (await second.GetAsync("/api/orders")).IsRefused(401, "not_signed_in");

        // The older request has taken its time and is stopped before its statement. The later one overtakes it.
        var gate = new Gate();
        var statements = 0;
        app.Faults.BeforeCommand = command =>
            command.CommandText.Contains("UPDATE sessions", StringComparison.Ordinal) && Interlocked.Increment(ref statements) == 1
                ? gate.StopHereAsync()
                : Task.CompletedTask;
        var older = first.GetAsync("/api/orders");
        await gate.ReachedAsync();
        app.Clock.AdvanceSeconds(4);
        (await first.GetAsync("/api/orders")).IsOk();
        gate.Open();
        (await older).IsOk();

        Assert.Equal(
            new DateTime(2027, 1, 4, 10, 12, 4, DateTimeKind.Utc),
            await database.ScalarAsync<DateTime>("SELECT max(last_request_at) FROM sessions"));
    }

    [Theory(Timeout = Limit.Normal)]
    [InlineData('a')]
    [InlineData('b')]
    [InlineData('c')]
    [InlineData('d')]
    [InlineData('e')]
    public async Task TC_130_Changed_settings_are_really_used(char part)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database, options =>
        {
            foreach (var (name, value) in part switch
            {
                'a' => new[] { ("DefaultPageSize", "3"), ("MaxPageSize", "4") },
                'b' => [("SessionIdleSeconds", "60"), ("SessionMaxSeconds", "120")],
                'c' => [("SignInFailuresPerUserName", "2")],
                'd' => [("SignInFailuresPerSource", "3")],
                _ => [("SignUpsPerSource", "2")],
            })
            {
                options.Settings[name] = value;
            }
        });
        switch (part)
        {
            case 'a':
                var (customer, customerId) = await app.CustomerAsync();
                for (var i = 0; i < 5; i++)
                {
                    await database.AddOrderAsync(customerId, await database.AddProductAsync($"Sample product {i}"));
                }

                foreach (var path in new[] { "/api/products", "/api/orders" })
                {
                    Assert.Equal(3, (await customer.GetAsync(path)).IsOk().Json.GetProperty("items").GetArrayLength());
                    Assert.Equal(4, (await customer.GetAsync($"{path}?pageSize=4")).IsOk().Json.GetProperty("items").GetArrayLength());
                    Assert.Equal("whole number from 1 to 4", (await customer.GetAsync($"{path}?pageSize=5")).IsInvalid("pageSize").RuleOf("pageSize"));
                }

                break;

            case 'b':
                var (session, _) = await app.CustomerAsync();
                foreach (var seconds in new[] { 30, 30, 30, 29 })
                {
                    app.Clock.AdvanceSeconds(seconds);
                    (await session.GetAsync("/api/orders")).IsOk();
                }

                app.Clock.AdvanceSeconds(2);
                (await session.GetAsync("/api/orders")).IsRefused(401, "not_signed_in");
                break;

            case 'c':
                await database.AddAccountAsync("sample.user");
                await FailsAsync("sample.user");
                await FailsAsync("sample.user");
                app.Clock.AdvanceSeconds(1);
                (await app.Visitor.TrySignInAsync("sample.user")).IsRefused(429, "too_many_requests");
                break;

            case 'd':
                await database.AddAccountAsync("sample.user");
                await FailsAsync("nobody1");
                await FailsAsync("nobody2");
                await FailsAsync("nobody3");
                (await app.Visitor.TrySignInAsync("sample.user")).IsRefused(429, "too_many_requests");
                break;

            case 'e':
                (await app.Visitor.SignUpAsync("sample.user1")).IsCreated();
                (await app.Visitor.SignUpAsync("sample.user2")).IsCreated();
                (await app.Visitor.SignUpAsync("sample.user3")).IsRefused(429, "too_many_requests");
                break;
        }

        async Task FailsAsync(string userName) =>
            (await app.Visitor.TrySignInAsync(userName, "another-pass-1")).IsRefused(401, "sign_in_failed");
    }

    private static int At(int minutes) => minutes * 60;

    private static IEnumerable<int> EveryFourMinutesUntil(int minute) => Enumerable.Range(1, minute / 4).Select(i => At(i * 4));
}
