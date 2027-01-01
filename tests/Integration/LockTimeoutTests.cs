using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OrderProcessing.Platform.Database;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

[Collection(nameof(Alone))]
public sealed class LockTimeoutTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_070_A_lock_that_is_not_free()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync();
        var (customer, customerId) = await app.CustomerAsync();
        var pending = await database.AddOrderAsync(customerId, product);

        await using (await Hold.ProductAsync(database, product))
        await using (await Hold.OrderAsync(database, pending))
        {
            var watch = Stopwatch.StartNew();
            var answers = await Task.WhenAll(
                TimedAsync(watch, customer.OrderAsync(null, (product, 1, 10.50m))), TimedAsync(watch, customer.CancelAsync(pending)));

            Assert.All(answers, answer =>
            {
                answer.Answer.IsRefused(503, "try_again");
                Assert.Equal(1, answer.Answer.RetryAfter);
                Assert.InRange(answer.Seconds, 4.9, 7);
            });
        }

        Assert.Equal(1, await database.CountAsync("orders"));
        Assert.Equal("PENDING", await database.StatusOfAsync(pending));

        await using (var db = await app.Services.GetRequiredService<TransactionRunner>().OpenAsync(CancellationToken.None))
        {
            var timeout = await db.Database.SqlQueryRaw<string>("SELECT current_setting('lock_timeout') AS \"Value\"").ToListAsync();
            Assert.Equal("5s", Assert.Single(timeout));
        }

        app.Faults.BeforeCommand = command =>
            command.CommandText.Contains("INSERT INTO orders", StringComparison.Ordinal) ? throw Faults.CommandTimeout() : Task.CompletedTask;
        (await customer.OrderAsync(null, (product, 1, 10.50m))).IsRefused(503, "try_again");
        Assert.Equal(1, await database.CountAsync("orders"));
    }

    private static async Task<(Answer Answer, double Seconds)> TimedAsync(Stopwatch watch, Task<Answer> request) =>
        (await request, watch.Elapsed.TotalSeconds);
}
