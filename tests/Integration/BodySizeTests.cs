using System.Net;
using System.Net.Sockets;
using System.Text;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class BodySizeTests
{
    private const int Largest = 262_144;
    private const int TooLarge = 300 * 1024;

    private const string Everything =
        """
        SELECT coalesce((SELECT string_agg(p::text, E'\n' ORDER BY id) FROM products p), '') || ' / '
          || coalesce((SELECT string_agg(o::text, E'\n' ORDER BY id) FROM orders o), '') || ' / '
          || coalesce((SELECT string_agg(a::text, E'\n' ORDER BY id) FROM accounts a), '')
        """;

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_095_Requests_that_are_too_large()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var active = await database.AddProductAsync("Sample product 1", 10.50m);
        var inactive = await database.AddProductAsync("Sample product 2", 3.20m, isActive: false);
        var (customer, customerId) = await app.CustomerAsync();
        var (admin, _) = await app.AdminAsync();
        var pending = await database.AddOrderAsync(customerId, active);
        var processing = await database.AddOrderAsync(customerId, active, "PROCESSING");
        var order = $$"""{"lines":[{"productId":"{{active}}","quantity":1,"expectedPrice":10.50}]}""";

        (await customer.PostAsync("/api/orders", Body(order, Largest, withLength: true))).IsCreated();
        (await customer.PostAsync("/api/orders", Body(order, Largest, withLength: false))).IsCreated();
        var before = await database.ScalarAsync<string>(Everything);
        Assert.Equal(4, await database.CountAsync("orders"));

        // Every function with a body that would be right if it were shorter.
        (Caller Caller, HttpMethod Method, string Path, string Text)[] functions =
        [
            (app.Visitor, HttpMethod.Post, "/api/accounts", """{"userName":"new.user","password":"invented-pass-1"}"""),
            (app.Visitor, HttpMethod.Post, "/api/sessions", """{"userName":"sample.user","password":"invented-pass-1"}"""),
            (customer, HttpMethod.Get, "/api/products", ""),
            (admin, HttpMethod.Post, "/api/products", """{"name":"Sample product 3","price":1.00}"""),
            (admin, HttpMethod.Put, $"/api/products/{active}/price", """{"price":12.00}"""),
            (admin, HttpMethod.Post, $"/api/products/{active}/deactivate", ""),
            (admin, HttpMethod.Post, $"/api/products/{inactive}/reactivate", ""),
            (customer, HttpMethod.Post, "/api/orders", order),
            (customer, HttpMethod.Get, $"/api/orders/{pending}", ""),
            (customer, HttpMethod.Get, "/api/orders", ""),
            (customer, HttpMethod.Post, $"/api/orders/{pending}/cancel", ""),
            (admin, HttpMethod.Put, $"/api/orders/{processing}/status", """{"status":"SHIPPED"}"""),
            (customer, HttpMethod.Get, "/unknown", ""),
        ];
        var sessions = await database.CountAsync("sessions");
        foreach (var withLength in new[] { false, true })
        {
            (await customer.PostAsync("/api/orders", Body(order, Largest + 1, withLength))).IsRefused(413, "request_too_large");
            foreach (var (caller, method, path, text) in functions)
            {
                (await caller.SendAsync(method, path, Body(text, TooLarge, withLength))).IsRefused(413, "request_too_large");
            }

            // A simple client reads only after it has sent everything. It must get the answer too, and not a broken connection.
            Assert.StartsWith("HTTP/1.1 413 ", await SendAllThenReadAsync(app.Address, customer.Token!, withLength), StringComparison.Ordinal);
        }

        Assert.Equal(before, await database.ScalarAsync<string>(Everything));
        Assert.Equal(sessions, await database.CountAsync("sessions"));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_096_Too_large_requests_are_counted()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var (customer, _) = await app.CustomerAsync();
        for (var group = 1; group <= 7; group++)
        {
            Assert.All(await Task.WhenAll(Enumerable.Range(1, 17).Select(_ => customer.GetAsync("/api/products"))), answer => answer.IsOk());
        }

        (await customer.SendAsync(HttpMethod.Get, "/api/products", Body("", TooLarge, withLength: true))).IsRefused(413, "request_too_large");
        (await customer.GetAsync("/api/products")).IsRefused(429, "too_many_requests");

        // 7 times 17 requests are the 119 normal ones. The clock stands still, so all are in one minute.
        var visitor = app.Visitor.From("192.0.2.10");
        for (var number = 1; number <= 7; number++)
        {
            (await visitor.SignUpAsync($"new.user.{number}")).IsCreated();
        }

        for (var number = 8; number <= 10; number++)
        {
            var body = $$"""{"userName":"new.user.{{number}}","password":"invented-pass-1"}""";
            (await visitor.PostAsync("/api/accounts", Body(body, TooLarge, withLength: number % 2 == 0))).IsRefused(413, "request_too_large");
        }

        (await visitor.SignUpAsync("new.user.11")).IsRefused(429, "too_many_requests");
        Assert.Equal(0, await database.CountAsync("accounts", "user_name IN ('new.user.8', 'new.user.9', 'new.user.10', 'new.user.11')"));
        Assert.Equal(7, await database.CountAsync("accounts", "user_name LIKE 'new.user.%'"));
    }

    /// <summary>The text, filled with spaces to this number of bytes.</summary>
    private static HttpContent Body(string text, int length, bool withLength)
    {
        var bytes = Encoding.UTF8.GetBytes(text.PadRight(length));
        Assert.Equal(length, bytes.Length);
        HttpContent content = withLength ? new ByteArrayContent(bytes) : new WithoutLength(bytes);
        content.Headers.ContentType = new("application/json");
        return content;
    }

    private static async Task<string> SendAllThenReadAsync(Uri address, string token, bool withLength)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, address.Port);
        var stream = client.GetStream();
        var size = withLength ? $"Content-Length: {TooLarge}" : "Transfer-Encoding: chunked";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"POST /api/orders HTTP/1.1\r\nHost: {address.Authority}\r\nAuthorization: Bearer {token}\r\nContent-Type: application/json\r\n{size}\r\n\r\n"));
        var part = Encoding.ASCII.GetBytes(new string(' ', 10_240));
        for (var sent = 0; sent < TooLarge; sent += part.Length)
        {
            await stream.WriteAsync(withLength ? part : [.. "2800\r\n"u8, .. part, .. "\r\n"u8]);
            await Task.Delay(5);
        }

        if (!withLength)
        {
            await stream.WriteAsync("0\r\n\r\n"u8.ToArray());
        }

        using var reader = new StreamReader(stream);
        return await reader.ReadLineAsync() ?? "";
    }

    /// <summary>A body whose length is not named, so it is sent in chunks.</summary>
    private sealed class WithoutLength(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
