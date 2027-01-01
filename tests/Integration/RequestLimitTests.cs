using System.Collections.Concurrent;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class RequestLimitTests
{
    [Theory(Timeout = Limit.Normal)]
    [InlineData("two sessions")]
    [InlineData("clock set back")]
    [InlineData("200 requests")]
    public async Task TC_101_Request_limit(string part)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync();
        var (first, customerId) = await app.CustomerAsync();
        switch (part)
        {
            case "two sessions":
                var second = await app.Visitor.SignInAsync("sample.user");
                var (other, _) = await app.CustomerAsync("other.user");

                app.Clock.AdvanceTo(10, 0, 20);
                await SendAcceptedAsync(1, first, second);
                app.Clock.AdvanceTo(10, 0, 50);
                await SendAcceptedAsync(119, first, second);
                app.Clock.AdvanceTo(10, 1, 0);
                IsLimited(await first.OrderAsync(null, (product, 1, 10.50m)), 20);
                IsLimited(await second.OrderAsync(null, (product, 1, 10.50m)), 20);
                Assert.Equal(0, await database.CountAsync("orders"));
                (await other.GetAsync("/api/orders")).IsOk();

                app.Clock.AdvanceTo(10, 1, 20);
                await SendAcceptedAsync(120, first, second);
                IsLimited(await second.GetAsync("/api/orders"), 60);

                app.Clock.AdvanceTo(10, 2, 50);
                await SendAcceptedAsync(1, first, second);
                app.Clock.AdvanceTo(10, 3, 40);
                await SendAcceptedAsync(119, first, second);
                app.Clock.AdvanceTo(10, 3, 45);
                IsLimited(await first.GetAsync("/api/orders"), 5);

                await HasLimitEntriesAsync(3);
                break;

            case "clock set back":
                await SendAcceptedAsync(120, first);
                app.Clock.MoveClockOnly(TimeSpan.FromSeconds(-100));
                app.Clock.AdvanceSeconds(59);
                IsLimited(await first.GetAsync("/api/orders"), 1);
                app.Clock.AdvanceSeconds(1);
                (await first.GetAsync("/api/orders")).IsOk();
                break;

            case "200 requests":
                var statuses = new ConcurrentBag<int>();
                await InGroupsAsync(200, async _ => statuses.Add((await first.GetAsync("/api/orders")).Status));

                Assert.Equal((120, 80), (statuses.Count(status => status == 200), statuses.Count(status => status == 429)));
                await HasLimitEntriesAsync(1);
                break;
        }

        // Some are refused for their content or for a missing right. They count like every other one.
        Task SendAcceptedAsync(int count, params Caller[] sessions) => InGroupsAsync(count, async i =>
        {
            var session = sessions[i % sessions.Length];
            switch (i % 10)
            {
                case 3:
                    (await session.GetAsync("/api/orders?page=0")).IsInvalid("page");
                    break;
                case 6:
                    (await session.SetPriceAsync(product, 12.00m)).IsRefused(403, "not_allowed");
                    break;
                default:
                    (await session.GetAsync("/api/orders")).IsOk();
                    break;
            }
        });

        async Task HasLimitEntriesAsync(int count)
        {
            var entries = await database.AuditAsync("request_limit_reached");
            Assert.Equal(count, entries.Count);
            Assert.All(entries, entry => Assert.Equal(("account", customerId), ((string)entry["actor"]!, (Guid)entry["account_id"]!)));
        }
    }

    [Theory(Timeout = Limit.Normal)]
    [InlineData('a')]
    [InlineData('b')]
    [InlineData('c')]
    public async Task TC_102_Ended_sessions_never_count(char part)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database, options =>
        {
            options.Clock = new TestClock(TestClock.TenOClock.AddMinutes(-10));
            if (part == 'c')
            {
                options.Settings["RequestsPerMinute"] = "2";
            }
        });
        var (ended, _) = await app.CustomerAsync();
        app.Clock.AdvanceTo(10, 0, 0);
        if (part == 'a')
        {
            (await ended.GetAsync("/api/orders")).IsRefused(401, "not_signed_in");
        }

        var open = await app.Visitor.SignInAsync("sample.user");
        switch (part)
        {
            case 'a':
                app.Clock.AdvanceTo(10, 0, 30);
                await AcceptedAsync(120);
                IsLimited(await open.GetAsync("/api/orders"), 60);
                app.Clock.AdvanceTo(10, 1, 29);
                IsLimited(await open.GetAsync("/api/orders"), 1);
                app.Clock.AdvanceTo(10, 1, 30);
                await AcceptedAsync(1);
                break;

            case 'b':
                for (var i = 0; i < 120; i++)
                {
                    await AcceptedAsync(1);
                    if (i < 50)
                    {
                        (await ended.GetAsync("/api/orders")).IsRefused(401, "not_signed_in");
                    }
                }

                IsLimited(await open.GetAsync("/api/orders"), 60);
                break;

            case 'c':
                Task<Answer> first, second;
                await using (var hold = await Hold.TakeAsync(database, "SELECT 1 FROM sessions FOR UPDATE"))
                {
                    first = open.GetAsync("/api/orders");
                    second = open.GetAsync("/api/orders");
                    await hold.WaitForAsync(2);
                    IsLimited(await open.GetAsync("/api/orders"), 1);
                    Assert.Empty(await database.AuditAsync("request_limit_reached"));
                    app.Clock.AdvanceSeconds(5);
                }

                (await first).IsOk();
                (await second).IsOk();
                Assert.Empty(await database.AuditAsync("request_limit_reached"));

                // The minute began when the first one came in, and not when it was confirmed 5 seconds later.
                IsLimited(await open.GetAsync("/api/orders"), 55);
                break;
        }

        Task AcceptedAsync(int count) => InGroupsAsync(count, async _ => (await open.GetAsync("/api/orders")).IsOk());
    }

    /// <summary>
    /// Sends requests that belong to the same moment of the clock, 10 at a time. Each group ends before the next one
    /// begins, so the count is exact after every group.
    /// </summary>
    internal static async Task InGroupsAsync(int count, Func<int, Task> send)
    {
        foreach (var group in Enumerable.Range(0, count).Chunk(10))
        {
            await Task.WhenAll(group.Select(send));
        }
    }

    private static void IsLimited(Answer answer, int secondsToWait)
    {
        answer.IsRefused(429, "too_many_requests");
        Assert.Equal(secondsToWait, answer.RetryAfter);
    }
}
