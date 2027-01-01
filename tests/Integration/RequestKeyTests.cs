using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class RequestKeyTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_014_Same_key_same_request()
    {
        // A real clock shows more digits than PostgreSQL can store, and the repeated answer must still be the same.
        await using var scene = await OrderScene.StartAsync(configure: options => options.Clock = new TestClock(TestClock.TenOClock.AddTicks(1_234_567)));
        Task<Answer> SendAsync() => scene.Customer.OrderAsync("K1", (scene.P1, 2, 10.50m));

        var first = (await SendAsync()).IsCreated();
        Assert.NotNull(first.Response.Headers.Location);
        var second = (await SendAsync()).IsOk();
        Assert.Equal(first.Text, second.Text);
        Assert.Null(second.Response.Headers.Location);
        (await scene.Admin.SetPriceAsync(scene.P1, 12.00m)).IsOk();
        var third = (await SendAsync()).IsOk();
        Assert.Equal(first.Text, third.Text);
        Assert.Equal([(scene.P1, 2, 10.50m, 21.00m)], OrderScene.LinesOf(third));
        await scene.HasOrdersAsync(1, 1);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_015_Same_key_other_lines()
    {
        await using var scene = await OrderScene.StartAsync();
        var (p1, p2) = (scene.P1, scene.P2);
        var p3 = await scene.Database.AddProductAsync("Sample product 3", 1.00m);
        var first = (await scene.Customer.OrderAsync("K1", (p1, 2, 10.50m), (p2, 3, 3.20m))).IsCreated();

        (Guid, int, decimal)[][] others =
        [
            [(p1, 2, 10.50m), (p2, 4, 3.20m)],
            [(p1, 2, 10.50m), (p3, 3, 1.00m)],
            [(p1, 2, 10.50m), (p2, 3, 3.00m)],
            [(p1, 2, 10.50m)],
            [(p1, 2, 10.50m), (p2, 3, 3.20m), (p3, 1, 1.00m)],
        ];
        foreach (var lines in others)
        {
            (await scene.Customer.OrderAsync("K1", lines)).IsRefused(409, "request_key_reused");
            Assert.Equal(first.Text, (await scene.Customer.ReadOrderAsync(first.Id)).IsOk().Text);
            await scene.HasOrdersAsync(1, 2);
        }

        // D-009: the order of the lines does not count.
        Assert.Equal(first.Text, (await scene.Customer.OrderAsync("K1", (p2, 3, 3.20m), (p1, 2, 10.50m))).IsOk().Text);
        await scene.HasOrdersAsync(1, 2);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_016_No_key_and_one_key_for_two_customers()
    {
        await using var scene = await OrderScene.StartAsync();
        var line = (scene.P1, 1, 10.50m);
        var one = (await scene.Customer.OrderAsync(null, line)).IsCreated().Id;
        var two = (await scene.Customer.OrderAsync(null, line)).IsCreated().Id;
        Assert.NotEqual(one, two);
        await scene.HasOrdersAsync(2, 2);

        var (other, _) = await scene.App.CustomerAsync("other.user");
        var ofA = (await scene.Customer.OrderAsync("K1", line)).IsCreated().Id;
        var ofB = (await other.OrderAsync("K1", line)).IsCreated().Id;
        Assert.NotEqual(ofA, ofB);
        await scene.HasOrdersAsync(4, 4);

        (await scene.Customer.ReadOrderAsync(ofB)).IsRefused(404, "not_found");
        (await other.ReadOrderAsync(ofA)).IsRefused(404, "not_found");
        Assert.Equal([ofB], OrderScene.ItemsOf(await other.GetAsync("/api/orders")).Select(item => item.GetProperty("id").GetGuid()));
        Assert.Equal(new[] { one, two, ofA }.Order(),
            OrderScene.ItemsOf(await scene.Customer.GetAsync("/api/orders")).Select(item => item.GetProperty("id").GetGuid()).Order());
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_017_Limits_of_the_key_and_a_key_after_a_refusal()
    {
        await using var scene = await OrderScene.StartAsync(price1: 12.00m);
        var line = (scene.P1, 1, 12.00m);
        (await scene.Customer.OrderAsync("k", line)).IsCreated();
        (await scene.Customer.OrderAsync(new string('k', 100), line)).IsCreated();
        await scene.HasOrdersAsync(2, 2);

        (await scene.Customer.OrderAsync(new string('k', 101), line)).IsInvalid("Idempotency-Key");
        (await scene.Customer.OrderAsync("", line)).IsInvalid("Idempotency-Key");
        var twice = await SendKeyTwiceAsync(scene.App.Address, scene.Customer.Token!, Caller.Order(line));
        Assert.StartsWith("HTTP/1.1 400 ", twice, StringComparison.Ordinal);
        Assert.Contains("\"code\":\"invalid_input\"", twice, StringComparison.Ordinal);
        Assert.Contains("\"field\":\"Idempotency-Key\"", twice, StringComparison.Ordinal);
        await scene.HasOrdersAsync(2, 2);

        (await scene.Customer.OrderAsync("K2", (scene.P1, 0, 12.00m))).IsInvalid("lines[0].quantity");
        (await scene.Customer.OrderAsync("K2", (scene.P1, 1, 10.50m))).IsRefused(409, "price_changed");
        var order = (await scene.Customer.OrderAsync("K2", line)).IsCreated();
        Assert.Equal([(scene.P1, 1, 12.00m, 12.00m)], OrderScene.LinesOf(order));
        Assert.Equal(1, await scene.Database.CountAsync("orders", "request_key = 'K2'"));
        await scene.HasOrdersAsync(3, 3);
    }

    /// <summary>Two header lines, written directly to the connection, because HttpClient joins them into one.</summary>
    private static async Task<string> SendKeyTwiceAsync(Uri address, string token, object order)
    {
        var body = JsonSerializer.Serialize(order);
        using var connection = new TcpClient();
        await connection.ConnectAsync(IPAddress.Parse(address.Host == "localhost" ? "127.0.0.1" : address.Host.Trim('[', ']')), address.Port);
        var stream = connection.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"POST /api/orders HTTP/1.1\r\nHost: test\r\nConnection: close\r\nAuthorization: Bearer {token}\r\n"
            + $"Idempotency-Key: K9\r\nIdempotency-Key: K9\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\n\r\n{body}"));
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }
}

public sealed class RequestKeyRaceTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_018_Two_equal_requests_at_the_same_moment()
    {
        await using var scene = await OrderScene.StartAsync();

        async Task<List<Answer>> RaceAsync(string key, int quantityA, int quantityB)
        {
            Task<Answer>[] requests;
            await using (var hold = await Hold.ProductAsync(scene.Database, scene.P1))
            {
                requests =
                [
                    scene.Customer.OrderAsync(key, (scene.P1, quantityA, 10.50m)),
                    scene.Customer.OrderAsync(key, (scene.P1, quantityB, 10.50m)),
                ];
                await hold.WaitForAsync(2);
            }

            return [.. await Task.WhenAll(requests)];
        }

        var equal = (await RaceAsync("K1", 2, 2)).OrderBy(answer => answer.Status).ToList();
        Assert.Equal(equal[0].IsOk().Id, equal[1].IsCreated().Id);
        Assert.Equal(equal[0].Text, equal[1].Text);
        await scene.HasOrdersAsync(1, 1);

        var different = (await RaceAsync("K2", 2, 3)).OrderBy(answer => answer.Status).ToList();
        different[0].IsCreated();
        different[1].IsRefused(409, "request_key_reused");
        await scene.HasOrdersAsync(2, 2);
    }

    [Theory(Timeout = Limit.Normal)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TC_019_A_price_change_or_a_deactivation_between_two_equal_requests(bool deactivation)
    {
        await using var scene = await OrderScene.StartAsync();
        Task<Answer> first;
        Task<Answer> change;
        Task<Answer> second;
        await using (var hold = await Hold.ProductAsync(scene.Database, scene.P1))
        {
            first = scene.Customer.OrderAsync("K1", (scene.P1, 2, 10.50m));
            await hold.WaitForAsync(1);
            change = deactivation ? scene.Admin.DeactivateAsync(scene.P1) : scene.Admin.SetPriceAsync(scene.P1, 12.00m);
            await hold.WaitForAsync(2);
            second = scene.Customer.OrderAsync("K1", (scene.P1, 2, 10.50m));
            await hold.WaitForAsync(3);
        }

        var order = (await first).IsCreated();
        (await change).IsOk();
        Assert.Equal(order.Text, (await second).IsOk().Text);
        Assert.Equal(21.00m, OrderScene.TotalOf(order));
        await scene.HasOrdersAsync(1, 1);
        var product = Assert.Single(await scene.Database.QueryAsync("SELECT price, is_active FROM products WHERE id = $1", scene.P1));
        Assert.Equal(deactivation ? (10.50m, false) : (12.00m, true), ((decimal)product["price"]!, (bool)product["is_active"]!));
    }
}
