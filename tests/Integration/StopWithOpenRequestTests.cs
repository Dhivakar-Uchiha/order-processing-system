using System.Net.Sockets;
using System.Text;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

/// <summary>Found by the code review: a request that is still open at a stop must not take the time of the job (NFR-009).</summary>
public sealed class StopWithOpenRequestTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task The_job_is_told_at_once_although_a_caller_still_sends()
    {
        await using var database = await TestDatabase.CreateAsync();
        // The first start makes the tables.
        await using (await TestApp.StartAsync(database))
        {
        }

        var product = await database.AddProductAsync();
        var customer = await database.AddAccountAsync("sample.user");
        await database.AddManyOrdersAsync(customer, product, 2_500, TestClock.TenOClock.UtcDateTime);
        var inBatchTwo = await database.ScalarAsync<Guid>("SELECT id FROM orders ORDER BY created_at, id OFFSET 1499 LIMIT 1");
        await using var hold = await Hold.OrderAsync(database, inBatchTwo);
        await using var app = await TestApp.StartAsync(database, options => options.WithJobTimer = true);
        await hold.WaitForAsync(1);

        using var caller = new TcpClient();
        await caller.ConnectAsync(app.Address.Host, app.Address.Port);
        await caller.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
            $"POST /api/sessions HTTP/1.1\r\nHost: {app.Address.Authority}\r\nContent-Type: application/json\r\nContent-Length: 1000\r\n\r\n{{"));
        await Task.Delay(300);

        var stop = app.StopAsync();
        await Task.Delay(500);
        await hold.ReleaseAsync();
        await TestApp.UntilAsync(() => app.Log("job_finished", "job_failed").Count > 0, "the run has ended");
        Assert.False(stop.IsCompleted, "The request was no longer open, so this test has shown nothing.");
        caller.Close();
        await stop;

        var failed = Assert.Single(app.Log("job_finished", "job_failed"));
        Assert.Equal("job_failed", failed.GetProperty("event").GetString());
        Assert.Equal("application stops", failed.GetProperty("reason").GetString());
        Assert.Equal(2_000, failed.GetProperty("movedOrders").GetInt32());
        Assert.Equal(500, await database.CountAsync("orders", "status = 'PENDING'"));
        // A caller who breaks off is no failure of the application.
        Assert.Empty(app.Log("request_failed"));
    }
}
