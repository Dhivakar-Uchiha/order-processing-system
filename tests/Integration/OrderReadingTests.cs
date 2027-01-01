using System.Net;
using System.Text;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class OrderReadingTests
{
    private const string Mark = "mark-7f3a";

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_013_Orders_that_cannot_be_read()
    {
        await using var scene = await OrderScene.StartAsync();
        var (database, p1) = (scene.Database, scene.P1);
        var accounts = await database.CountAsync("accounts");
        var line = $$"""{"productId":"{{p1}}","quantity":1,"expectedPrice":10.50}""";

        async Task<Answer> SendAsync(Caller caller, HttpMethod method, string path, string body, string contentType = "application/json")
        {
            var answer = await caller.SendAsync(method, path, new StringContent(body, Encoding.UTF8, contentType));
            Assert.DoesNotContain(Mark, answer.Text, StringComparison.Ordinal);
            return answer;
        }

        // a) An order that cannot be read.
        Task<Answer> OrderAsync(string body) => SendAsync(scene.Customer, HttpMethod.Post, "/api/orders", body);
        (await OrderAsync($"{Mark} is no JSON")).IsInvalid("body");
        (await OrderAsync($$"""{"lines":[{{line}}],"note":"{{Mark}}"}""")).IsRefused(400, "invalid_input");
        (await OrderAsync($$"""{"lines":[{{line}}],"lines":[{{line}}]}""")).IsRefused(400, "invalid_input");
        (await OrderAsync($$"""{"lines":[{"productId":"{{p1}}","quantity":"{{Mark}}","expectedPrice":10.50}]}""")).IsInvalid("lines[0].quantity");
        (await OrderAsync("""{"lines":[null]}""")).IsInvalid("lines[0]");

        // b) Every function with a body: null, nothing, each field null, each field left out, and the wrong type of body.
        (Caller Caller, HttpMethod Method, string Path, string Prefix, (string Name, string Value)[] Fields)[] functions =
        [
            (scene.App.Visitor, HttpMethod.Post, "/api/accounts", "", [("userName", $"\"{Mark}\""), ("password", $"\"{Mark}-password\"")]),
            (scene.App.Visitor, HttpMethod.Post, "/api/sessions", "", [("userName", $"\"{Mark}\""), ("password", $"\"{Mark}-password\"")]),
            (scene.Admin, HttpMethod.Post, "/api/products", "", [("name", $"\"{Mark}\""), ("price", "10.50")]),
            (scene.Admin, HttpMethod.Put, $"/api/products/{p1}/price", "", [("price", "77.70")]),
            (scene.Customer, HttpMethod.Post, "/api/orders", "", [("lines", $"[{line}]")]),
            (scene.Customer, HttpMethod.Post, "/api/orders", "lines[0].",
                [("productId", $"\"{p1}\""), ("quantity", "1"), ("expectedPrice", "10.50")]),
        ];
        foreach (var (caller, method, path, prefix, fields) in functions)
        {
            string Body(IEnumerable<(string Name, string Value)> sent)
            {
                var inner = $"{{{string.Join(',', sent.Select(field => $"\"{field.Name}\":{field.Value}"))}}}";
                return prefix.Length == 0 ? inner : $$"""{"lines":[{{inner}}]}""";
            }

            if (prefix.Length == 0)
            {
                (await SendAsync(caller, method, path, "null")).IsInvalid("body");
                (await SendAsync(caller, method, path, Body(fields), "text/plain")).IsRefused(415, "unsupported_media_type");
            }

            (await SendAsync(caller, method, path, Body([]))).IsInvalid([.. fields.Select(field => prefix + field.Name)]);
            foreach (var (name, _) in fields)
            {
                var asNull = fields.Select(field => field.Name == name ? (name, "null") : field);
                var leftOut = fields.Where(field => field.Name != name);
                Assert.Equal("is missing", (await SendAsync(caller, method, path, Body(asNull))).IsInvalid(prefix + name).RuleOf(prefix + name));
                Assert.Equal("is missing", (await SendAsync(caller, method, path, Body(leftOut))).IsInvalid(prefix + name).RuleOf(prefix + name));
            }
        }

        // c) The database cannot hold this character.
        (await SendAsync(scene.App.Visitor, HttpMethod.Post, "/api/sessions", """{"userName":"ab\u0000c","password":"invented-pass-1"}"""))
            .IsInvalid("userName");

        await scene.HasOrdersAsync(0, 0);
        Assert.Equal(2, await database.CountAsync("products"));
        Assert.Equal(accounts, await database.CountAsync("accounts"));
        Assert.Equal(10.50m, await database.ScalarAsync<decimal>("SELECT price FROM products WHERE id = $1", p1));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_020_Read_an_order()
    {
        await using var scene = await OrderScene.StartAsync();
        var a = await scene.Database.AddProductAsync("Sample A", 10.50m, id: new Guid("0198c0de-0000-7000-8000-0000000000a1"));
        var b = await scene.Database.AddProductAsync("Sample B", 3.20m, id: new Guid("0198c0de-0000-7000-8000-0000000000b2"));
        var id = (await scene.Customer.OrderAsync(null, (b, 3, 3.20m), (a, 2, 10.50m))).IsCreated().Id;

        foreach (var (reader, asAdmin) in new[] { (scene.Customer, false), (scene.Admin, true) })
        {
            var order = (await reader.ReadOrderAsync(id)).IsOk();
            OrderScene.HasContractFields(order.Json, asAdmin);
            Assert.Equal(id, order.Id);
            Assert.Equal([(b, 3, 3.20m, 9.60m), (a, 2, 10.50m, 21.00m)], OrderScene.LinesOf(order));
            Assert.Equal(["Sample B", "Sample A"], order.Json.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("productName").GetString()));
            Assert.Equal(30.60m, OrderScene.TotalOf(order));
            Assert.Equal("PENDING", OrderScene.StatusOf(order));
            Assert.Equal("2027-01-04T10:00:00Z", order.Json.GetProperty("createdAt").GetString());
            Assert.Equal("2027-01-04T10:00:00Z", order.Json.GetProperty("updatedAt").GetString());

            var item = Assert.Single(OrderScene.ItemsOf(await reader.GetAsync("/api/orders")));
            OrderScene.HasContractFields(item, asAdmin, inList: true);
            Assert.Equal(id, item.GetProperty("id").GetGuid());
            Assert.Equal(30.60m, item.GetProperty("total").GetDecimal());
            if (asAdmin)
            {
                Assert.Equal(scene.CustomerId, order.Json.GetProperty("customerId").GetGuid());
                Assert.Equal(scene.CustomerId, item.GetProperty("customerId").GetGuid());
            }
        }
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_021_Unknown_order_ID()
    {
        await using var scene = await OrderScene.StartAsync();
        foreach (var id in new[] { Guid.CreateVersion7().ToString(), "abc", Guid.Empty.ToString() })
        {
            (await scene.Customer.GetAsync($"/api/orders/{id}")).IsRefused(404, "not_found");
            (await scene.Admin.GetAsync($"/api/orders/{id}")).IsRefused(404, "not_found");
        }
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task Only_the_exact_form_of_an_ID_finds_the_order()
    {
        await using var scene = await OrderScene.StartAsync();
        var order = (await scene.Customer.OrderAsync(null, (scene.P1, 1, 10.50m))).IsCreated().Json.GetProperty("id").GetString()!;
        Assert.StartsWith("0", order, StringComparison.Ordinal);

        (await scene.Customer.GetAsync($"/api/orders/{order.ToUpperInvariant()}")).IsOk();
        foreach (var id in new[] { $"%2B{order[1..]}", $"%20{order}", $"{order}%20", $"0x{order[2..]}" })
        {
            (await scene.Customer.GetAsync($"/api/orders/{id}")).IsRefused(404, "not_found");
        }
    }
}

public sealed class OrderListTests
{
    private static readonly DateTime TenOClock = TestClock.TenOClock.UtcDateTime;

    private static List<Guid> IdsOf(Answer list) => [.. OrderScene.ItemsOf(list).Select(item => item.GetProperty("id").GetGuid())];

    private static int TotalOf(Answer list) => list.Json.GetProperty("total").GetInt32();

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_022_List_with_and_without_a_filter()
    {
        await using var scene = await OrderScene.StartAsync();
        string[] statuses = ["PENDING", "SHIPPED", "SHIPPED", "PENDING", "SHIPPED"];
        var byTime = new List<Guid>();
        for (var minute = 0; minute < 5; minute++)
        {
            // The oldest order has the highest ID.
            var id = new Guid($"0198c0de-0000-7000-8000-00000000000{9 - minute}");
            byTime.Add(await scene.Database.AddOrderAsync(
                scene.CustomerId, scene.P1, statuses[minute], TenOClock.AddMinutes(minute), id: id));
        }

        // a)
        var all = await scene.Admin.GetAsync("/api/orders");
        Assert.Equal([byTime[4], byTime[3], byTime[2], byTime[1], byTime[0]], IdsOf(all));
        Assert.Equal(5, TotalOf(all));
        var shipped = await scene.Admin.GetAsync("/api/orders?status=SHIPPED");
        Assert.Equal([byTime[4], byTime[2], byTime[1]], IdsOf(shipped));
        Assert.Equal(3, TotalOf(shipped));
        var cancelled = await scene.Admin.GetAsync("/api/orders?status=CANCELLED");
        Assert.Empty(IdsOf(cancelled));
        Assert.Equal(0, TotalOf(cancelled));

        // b)
        foreach (var status in new[] { "PROCESSING", "DELIVERED", "CANCELLED" })
        {
            await scene.Database.AddOrderAsync(scene.CustomerId, scene.P1, status);
        }

        foreach (var (filter, count) in new[]
        {
            ("", 8), ("?status=PENDING", 2), ("?status=PROCESSING", 1), ("?status=SHIPPED", 3), ("?status=DELIVERED", 1), ("?status=CANCELLED", 1),
        })
        {
            var list = await scene.Admin.GetAsync($"/api/orders{filter}");
            Assert.Equal(count, IdsOf(list).Count);
            Assert.Equal(count, TotalOf(list));
            Assert.All(OrderScene.ItemsOf(list), item =>
                Assert.True(filter.Length == 0 || filter == $"?status={item.GetProperty("status").GetString()}"));
        }
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_023_Pages_of_orders()
    {
        await using var scene = await OrderScene.StartAsync();
        var customerB = await scene.Database.AddAccountAsync("other.user");
        await scene.Database.AddManyOrdersAsync(scene.CustomerId, scene.P1, 25, TenOClock.AddHours(-1), "SHIPPED");
        await scene.Database.AddManyOrdersAsync(customerB, scene.P1, 20, TenOClock);

        async Task<List<Guid>> PageAsync(Caller caller, string query, int count, int total, long page, int size)
        {
            var list = await caller.GetAsync($"/api/orders{query}");
            var ids = IdsOf(list);
            Assert.Equal(["items", "page", "pageSize", "total"], Answer.FieldsOf(list.Json));
            Assert.Equal((count, total, page, size),
                (ids.Count, TotalOf(list), list.Json.GetProperty("page").GetInt64(), list.Json.GetProperty("pageSize").GetInt32()));
            return ids;
        }

        List<Guid> seen =
        [
            .. await PageAsync(scene.Admin, "", 20, 45, 1, 20),
            .. await PageAsync(scene.Admin, "?page=2", 20, 45, 2, 20),
            .. await PageAsync(scene.Admin, "?page=3", 5, 45, 3, 20),
            .. await PageAsync(scene.Admin, "?page=4", 0, 45, 4, 20),
        ];
        Assert.Equal(45, seen.Distinct().Count());
        await PageAsync(scene.Admin, "?pageSize=1", 1, 45, 1, 1);
        Assert.Equal(seen, await PageAsync(scene.Admin, "?pageSize=100", 45, 45, 1, 100));
        await PageAsync(scene.Admin, "?page=9223372036854775807", 0, 45, long.MaxValue, 20);

        // The filter and the owner come before the page: none of these is among the 20 newest orders.
        List<Guid> shipped =
        [
            .. await PageAsync(scene.Admin, "?status=SHIPPED", 20, 25, 1, 20),
            .. await PageAsync(scene.Admin, "?status=SHIPPED&page=2", 5, 25, 2, 20),
        ];
        Assert.Equal(seen.Skip(20), shipped);
        Assert.Equal(shipped.Take(20), await PageAsync(scene.Customer, "", 20, 25, 1, 20));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_024_Wrong_values_of_the_list()
    {
        await using var scene = await OrderScene.StartAsync();
        const string Statuses = "PENDING, PROCESSING, SHIPPED, DELIVERED, CANCELLED";
        foreach (var (query, field, rule) in new[]
        {
            ("status=UNKNOWN", "status", Statuses),
            ("status=2", "status", Statuses),
            ("status=PENDING,SHIPPED", "status", Statuses),
            ("page=0", "page", "whole number from 1"),
            ("page=-1", "page", "whole number from 1"),
            ("page=abc", "page", "whole number from 1"),
            ("page=9223372036854775808", "page", "whole number from 1"),
            ("pageSize=0", "pageSize", "from 1 to 100"),
            ("pageSize=101", "pageSize", "from 1 to 100"),
            ("pageSize=abc", "pageSize", "from 1 to 100"),
            ("statsu=PENDING", "statsu", ""),
            ("page=1&page=2", "page", ""),
        })
        {
            var answer = (await scene.Admin.GetAsync($"/api/orders?{query}")).IsInvalid(field);
            Assert.Contains(rule, answer.RuleOf(field), StringComparison.Ordinal);
        }
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_025_Equal_times()
    {
        await using var scene = await OrderScene.StartAsync();
        var numbers = Enumerable.Range(1, 25).ToList();
        foreach (var number in numbers.Where(n => n % 3 == 0).Concat(numbers.Where(n => n % 3 == 2).Reverse()).Concat(numbers.Where(n => n % 3 == 1)))
        {
            await scene.Database.AddOrderAsync(scene.CustomerId, scene.P1, id: IdOf(number));
        }

        // Without statistics PostgreSQL reads by an index that ends with the ID, and the order would be right by luck.
        await scene.Database.ExecuteAsync("ANALYZE orders");

        Assert.Equal(numbers.Skip(5).Reverse().Select(IdOf), IdsOf(await scene.Admin.GetAsync("/api/orders")));
        Assert.Equal(numbers.Take(5).Reverse().Select(IdOf), IdsOf(await scene.Admin.GetAsync("/api/orders?page=2")));

        static Guid IdOf(int number) => new($"0198c0de-0000-7000-8000-{number:D12}");
    }
}
