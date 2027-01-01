using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class FailureTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_097_Unexpected_failure()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var (customer, _) = await app.CustomerAsync();

        app.Faults.BeforeCommand = command => command.CommandText.Contains("FROM products", StringComparison.Ordinal)
            ? throw Faults.Postgres("XX000", "a text with the mark Qx7vB2")
            : Task.CompletedTask;
        var answer = (await customer.GetAsync("/api/products")).IsRefused(500, "unexpected_failure");
        foreach (var hidden in new[] { "Qx7vB2", "Exception", "Npgsql", "OrderProcessing", "   at ", ".cs", "XX000" })
        {
            Assert.DoesNotContain(hidden, answer.Text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(["type", "title", "status", "code", "referenceNumber"], Answer.FieldsOf(answer.Json));
        await TestApp.UntilAsync(() => app.Log("request_failed").Count > 0, "the failure is in the system log");
        var entry = Assert.Single(app.Log("request_failed"));
        Assert.Equal(answer.ReferenceNumber, entry.GetProperty("referenceNumber").GetString());
        Assert.Equal(500, entry.GetProperty("status").GetInt32());
        Assert.Contains(entry.GetProperty("failure").EnumerateArray(), part => part.GetProperty("type").GetString() == "Npgsql.PostgresException");

        app.Faults.BeforeCommand = null;
        (await customer.GetAsync("/api/products")).IsOk();
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_098_The_database_is_away()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var relay = new TcpRelay(database);
        await using var app = await TestApp.StartAsync(database, options =>
        {
            options.ConnectionString = relay.ConnectionString;
            options.Settings["RequestsPerMinute"] = "2";
        });
        var (customer, _) = await app.CustomerAsync();

        relay.Close();
        for (var request = 0; request < 3; request++)
        {
            (await customer.GetAsync("/api/products")).IsRefused(503, "database_not_available");
        }

        relay.Open();
        app.Faults.BeforeCommand = command => command.CommandText.Contains("UPDATE sessions", StringComparison.Ordinal)
            ? throw Faults.Postgres("XX000")
            : Task.CompletedTask;
        for (var request = 0; request < 3; request++)
        {
            (await customer.GetAsync("/api/products")).IsRefused(500, "unexpected_failure");
        }

        app.Faults.BeforeCommand = null;
        (await customer.GetAsync("/api/products")).IsOk();
        (await customer.GetAsync("/api/products")).IsOk();
        (await customer.GetAsync("/api/products")).IsRefused(429, "too_many_requests");
    }

    /// <summary>Found by an audit: a connection that breaks during an upload stood in the system log as a failure of the application.</summary>
    [Theory(Timeout = Limit.Normal)]
    [InlineData("/api/orders")]
    [InlineData("/api/sessions")]
    public async Task A_caller_who_breaks_off_while_sending_is_no_failure(string path)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var (customer, _) = await app.CustomerAsync();
        await TestApp.UntilAsync(() => app.Log("request_finished").Count > 0, "the sign-in is in the system log");

        async Task<int> StatusAfterAsync(bool reset)
        {
            var before = app.Log("request_finished", "request_failed").Count;
            using var caller = new TcpClient();
            await caller.ConnectAsync(app.Address.Host, app.Address.Port);
            await caller.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                $"POST {path} HTTP/1.1\r\nHost: {app.Address.Authority}\r\nAuthorization: Bearer {customer.Token}\r\n"
                + "Content-Type: application/json\r\nContent-Length: 1000\r\n\r\n{"));
            await Task.Delay(300);
            // With a linger time of 0 the connection is reset and not closed. TcpClient itself would end it in the normal way first.
            caller.LingerState = new LingerOption(reset, 0);
            caller.Client.Close();

            await TestApp.UntilAsync(() => app.Log("request_finished", "request_failed").Count > before, "the request is in the system log");
            return app.Log("request_finished", "request_failed")[^1].GetProperty("status").GetInt32();
        }

        Assert.Equal(499, await StatusAfterAsync(reset: true));
        // A normal close only ends the body too early, so it is an input that is not complete. Nobody reads the answer.
        Assert.Contains(await StatusAfterAsync(reset: false), new[] { 400, 499 });
        Assert.Empty(app.Log("request_failed"));

        // The same kind of failure from any other place stays a failure.
        app.Faults.BeforeCommand = command => command.CommandText.Contains("FROM products", StringComparison.Ordinal)
            ? throw new IOException("invented by a test")
            : Task.CompletedTask;
        (await customer.GetAsync("/api/products")).IsRefused(500, "unexpected_failure");
        await TestApp.UntilAsync(() => app.Log("request_failed").Count > 0, "the failure is in the system log");
    }

    /// <summary>Found by a review: after the start of the answer its status cannot change any more, and the attempt was a failure of its own.</summary>
    [Theory(Timeout = Limit.Normal)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_caller_who_leaves_before_or_during_the_answer_has_one_entry(bool answerHasStarted)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database, options => options.Services = services => services.AddHttpContextAccessor());
        var (customer, _) = await app.CustomerAsync();
        var contexts = app.Services.GetRequiredService<IHttpContextAccessor>();
        var reached = new TaskCompletionSource<HttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Faults.BeforeCommand = async command =>
        {
            if (command.CommandText.Contains("FROM products", StringComparison.Ordinal))
            {
                var context = contexts.HttpContext!;
                if (answerHasStarted)
                {
                    await context.Response.Body.FlushAsync();
                }

                reached.SetResult(context.Response);
                await Task.Delay(Timeout.Infinite, context.RequestAborted);
            }
        };

        using (var caller = new TcpClient())
        {
            await caller.ConnectAsync(app.Address.Host, app.Address.Port);
            await caller.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                $"GET /api/products HTTP/1.1\r\nHost: {app.Address.Authority}\r\nAuthorization: Bearer {customer.Token}\r\n\r\n"));
            Assert.Equal(answerHasStarted, (await reached.Task).HasStarted);
            if (answerHasStarted)
            {
                using var reader = new StreamReader(caller.GetStream(), leaveOpen: true);
                Assert.Equal("HTTP/1.1 200 OK", await reader.ReadLineAsync());
            }
        }

        static bool IsOfProducts(System.Text.Json.JsonElement entry) => entry.GetProperty("route").GetString() == "/api/products";
        await TestApp.UntilAsync(() => app.Log("request_finished", "request_failed").Any(IsOfProducts), "the request is in the system log");
        app.Faults.BeforeCommand = null;
        (await customer.GetAsync("/api/orders")).IsOk();

        var entry = Assert.Single(app.Log("request_finished", "request_failed"), IsOfProducts);
        Assert.Equal(("request_finished", 499), (entry.GetProperty("event").GetString(), entry.GetProperty("status").GetInt32()));
        // The web server writes an entry of its own if the pipeline itself fails.
        Assert.DoesNotContain(app.Log(), line => line.GetProperty("event").GetString() == "ApplicationError");
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_129_SQL_inside_a_value_is_only_text()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync();
        var (first, _) = await app.CustomerAsync();
        var (second, _) = await app.CustomerAsync("second.user");
        var (admin, _) = await app.AdminAsync();
        var tables = await TablesAsync(database);
        Assert.Contains("orders", tables);
        var sessions = await database.CountAsync("sessions");

        // The rules for the input stop a quote at the sign-in before the query. So the text of every statement is looked at too:
        // no value of a caller may stand in it, harmless or not.
        var statements = new ConcurrentQueue<string>();
        app.Faults.BeforeCommand = command =>
        {
            statements.Enqueue(command.CommandText);
            return Task.CompletedTask;
        };

        const string Name = "x'); DROP TABLE orders; --";
        (await admin.PostAsync("/api/products", new { name = Name, price = 1.00m })).IsCreated();
        Assert.Contains(
            (await first.GetAsync("/api/products")).IsOk().Json.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("name").GetString() == Name);

        const string Key = "' OR '1'='1";
        var ofFirst = (await first.OrderAsync(Key, (product, 1, 10.50m))).IsCreated();
        var ofSecond = (await second.OrderAsync(Key, (product, 1, 10.50m))).IsCreated();
        Assert.NotEqual(ofFirst.Id, ofSecond.Id);
        Assert.Equal(ofFirst.Id, (await first.OrderAsync(Key, (product, 1, 10.50m))).IsOk().Id);

        (await first.GetAsync("/api/orders?status=" + Uri.EscapeDataString("PENDING' OR '1'='1"))).IsInvalid("status");
        (await app.Visitor.SignUpAsync("a' OR '1'='1")).IsInvalid("userName");
        (await app.Visitor.TrySignInAsync("a' OR '1'='1")).IsRefused(401, "sign_in_failed");
        (await app.Visitor.TrySignInAsync("sample.user' --")).IsRefused(401, "sign_in_failed");
        (await app.Visitor.TrySignInAsync("sample.user", "' OR '1'='1")).IsRefused(401, "sign_in_failed");
        (await app.Visitor.TrySignInAsync("harmless.name")).IsRefused(401, "sign_in_failed");
        (await app.Visitor.SignUpAsync("new.customer")).IsCreated();

        Assert.Contains(statements, statement => statement.Contains("FROM accounts", StringComparison.Ordinal));
        foreach (var value in new[] { "DROP TABLE", "'1'='1", "sample.user", "harmless.name", "new.customer" })
        {
            Assert.DoesNotContain(statements, statement => statement.Contains(value, StringComparison.OrdinalIgnoreCase));
        }

        Assert.Equal(sessions, await database.CountAsync("sessions"));
        Assert.Equal(tables, await TablesAsync(database));
        Assert.Equal((2, 2, 4), (await database.CountAsync("orders"), await database.CountAsync("products"), await database.CountAsync("accounts")));
    }

    private static async Task<string[]> TablesAsync(TestDatabase database) =>
        await database.ScalarAsync<string[]>("SELECT array_agg(tablename::text ORDER BY tablename) FROM pg_tables WHERE schemaname = 'public'");
}
