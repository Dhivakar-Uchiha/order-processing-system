using Npgsql;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class OrderStatusChangeTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_028_Status_of_an_unknown_order()
    {
        await using var scene = await OrderScene.StartAsync();
        (await scene.Admin.SetStatusAsync(Guid.CreateVersion7(), "SHIPPED")).IsRefused(404, "not_found");
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_029_Two_Admin_requests_at_the_same_moment()
    {
        await using var scene = await OrderScene.StartAsync();
        var id = await scene.Database.AddOrderAsync(scene.CustomerId, scene.P1, "PROCESSING");

        Task<Answer>[] requests;
        await using (var hold = await Hold.OrderAsync(scene.Database, id))
        {
            requests = [scene.Admin.SetStatusAsync(id, "SHIPPED"), scene.Admin.SetStatusAsync(id, "SHIPPED")];
            await hold.WaitForAsync(2);
        }

        var answers = (await Task.WhenAll(requests)).OrderBy(answer => answer.Status).ToList();
        Assert.Equal("SHIPPED", OrderScene.StatusOf(answers[0].IsOk()));
        Assert.Equal("SHIPPED", answers[1].IsRefused(409, "wrong_status").Json.GetProperty("currentStatus").GetString());
        Assert.Equal("SHIPPED", await scene.Database.StatusOfAsync(id));
        Assert.Single(await scene.Database.AuditAsync("order_status_changed"));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_030_SHIPPED_while_the_job_moves_the_order()
    {
        await using var scene = await OrderScene.StartAsync();
        var id = await scene.Database.AddOrderAsync(scene.CustomerId, scene.P1);
        var moved = -1;
        scene.App.Faults.AfterCommand = async command =>
        {
            if (moved == -1 && command.CommandText.StartsWith("UPDATE orders", StringComparison.Ordinal))
            {
                // The update of the Admin has found no row. Before the order is read again, the job moves it.
                moved = 0;
                moved = await scene.App.RunJobAsync();
            }
        };

        var answer = (await scene.Admin.SetStatusAsync(id, "SHIPPED")).IsOk();

        Assert.Equal(1, moved);
        Assert.Equal("SHIPPED", OrderScene.StatusOf(answer));
        Assert.Equal("SHIPPED", await scene.Database.StatusOfAsync(id));
        Assert.Equal([("PENDING", "PROCESSING"), ("PROCESSING", "SHIPPED")],
            (await scene.Database.AuditAsync("order_status_changed")).Select(entry => ((string)entry["old_status"]!, (string)entry["new_status"]!)));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_033_Cancel_in_every_other_status()
    {
        await using var scene = await OrderScene.StartAsync();
        foreach (var status in new[] { "PROCESSING", "SHIPPED", "DELIVERED", "CANCELLED" })
        {
            var id = await scene.Database.AddOrderAsync(scene.CustomerId, scene.P1, status, TestClock.TenOClock.UtcDateTime.AddMinutes(-1));
            var refused = (await scene.Customer.CancelAsync(id)).IsRefused(409, "wrong_status");
            Assert.Equal(status, refused.Json.GetProperty("currentStatus").GetString());

            var read = (await scene.Customer.ReadOrderAsync(id)).IsOk();
            Assert.Equal(status, OrderScene.StatusOf(read));
            Assert.Equal(TestClock.TenOClock.AddMinutes(-1), OrderScene.TimeOf(read, "updatedAt"));
        }

        Assert.Empty(await scene.Database.AuditAsync("order_status_changed"));
    }
}

public sealed class OrderShippingTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_026_Ship_and_deliver()
    {
        await using var scene = await OrderScene.StartAsync();
        var id = await scene.Database.AddOrderAsync(scene.CustomerId, scene.P1, "PROCESSING");

        foreach (var (status, seconds) in new[] { ("SHIPPED", 60), ("DELIVERED", 120) })
        {
            scene.App.Clock.AdvanceSeconds(60);
            var changed = (await scene.Admin.SetStatusAsync(id, status)).IsOk();
            OrderScene.HasContractFields(changed.Json, asAdmin: true);
            foreach (var answer in new[] { changed, (await scene.Admin.ReadOrderAsync(id)).IsOk() })
            {
                Assert.Equal(status, OrderScene.StatusOf(answer));
                Assert.Equal(TestClock.TenOClock.AddSeconds(seconds), OrderScene.TimeOf(answer, "updatedAt"));
                Assert.Equal(TestClock.TenOClock, OrderScene.TimeOf(answer, "createdAt"));
            }
        }

        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            scene.Database.ExecuteAsync("UPDATE orders SET status = 'LOST' WHERE id = $1", id));
        Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);
    }
}

public sealed class OrderForbiddenMoveTests
{
    private static readonly string[] AllStatuses = ["PENDING", "PROCESSING", "SHIPPED", "DELIVERED", "CANCELLED"];

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_027_Every_forbidden_move()
    {
        await using var scene = await OrderScene.StartAsync();
        var orders = new Dictionary<string, Guid>();
        foreach (var status in AllStatuses)
        {
            orders[status] = await scene.Database.AddOrderAsync(scene.CustomerId, scene.P1, status);
        }

        scene.App.Clock.AdvanceSeconds(30);

        async Task UnchangedAsync(string status)
        {
            var row = Assert.Single(await scene.Database.QueryAsync("SELECT status, updated_at FROM orders WHERE id = $1", orders[status]));
            Assert.Equal((status, TestClock.TenOClock.UtcDateTime), ((string)row["status"]!, (DateTime)row["updated_at"]!));
        }

        var refusals = 0;
        foreach (var from in AllStatuses)
        {
            foreach (var target in AllStatuses.Append("LOST"))
            {
                if ((from, target) is ("PROCESSING", "SHIPPED") or ("SHIPPED", "DELIVERED"))
                {
                    continue;
                }

                var answer = await scene.Admin.SetStatusAsync(orders[from], target);
                if (target is "SHIPPED" or "DELIVERED")
                {
                    answer.IsRefused(409, "wrong_status");
                    Assert.Equal(from, answer.Json.GetProperty("currentStatus").GetString());
                }
                else
                {
                    Assert.Equal("SHIPPED or DELIVERED", answer.IsInvalid("status").RuleOf("status"));
                }

                await UnchangedAsync(from);
                refusals++;
            }
        }

        Assert.Equal(28, refusals);
        foreach (var body in new[] { """{"status":2}""", """{"status":"2"}""", "{}", """{"status":null}""" })
        {
            (await scene.Admin.PutAsync($"/api/orders/{orders["PROCESSING"]}/status", body)).IsInvalid("status");
            await UnchangedAsync("PROCESSING");
        }

        Assert.Empty(await scene.Database.AuditAsync("order_status_changed"));
    }
}

public sealed class OrderCancellationTimeTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_032_Cancel_a_PENDING_order()
    {
        await using var scene = await OrderScene.StartAsync();
        var id = (await scene.Customer.OrderAsync(null, (scene.P1, 1, 10.50m))).IsCreated().Id;
        scene.App.Clock.AdvanceSeconds(60);

        var cancelled = (await scene.Customer.CancelAsync(id)).IsOk();
        OrderScene.HasContractFields(cancelled.Json);
        foreach (var answer in new[] { cancelled, (await scene.Customer.ReadOrderAsync(id)).IsOk() })
        {
            Assert.Equal("CANCELLED", OrderScene.StatusOf(answer));
            Assert.Equal(TestClock.TenOClock, OrderScene.TimeOf(answer, "createdAt"));
            Assert.Equal(TestClock.TenOClock.AddSeconds(60), OrderScene.TimeOf(answer, "updatedAt"));
        }
    }
}
