using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class AccessTests
{
    private const string AddedRoute = "/added-without-a-rule";

    /// <summary>The functions of the design and the rule of each one, written by hand.</summary>
    private static readonly string[] Functions =
    [
        "DELETE,GET,POST,PUT,... {*path}: signed-in",
        "GET /api/orders/{id}: orders.read",
        "GET /api/orders: orders.read",
        "GET /api/products: products.read",
        "POST /api/accounts: open",
        "POST /api/orders/{id}/cancel: orders.cancel",
        "POST /api/orders: orders.place",
        "POST /api/products/{id}/deactivate: products.manage",
        "POST /api/products/{id}/reactivate: products.manage",
        "POST /api/products: products.manage",
        "POST /api/sessions: open",
        "PUT /api/orders/{id}/status: orders.move",
        "PUT /api/products/{id}/price: products.manage",
    ];

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_090_Customer_calls_Admin_functions()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var active = await database.AddProductAsync("Sample product 1", 10.50m);
        var inactive = await database.AddProductAsync("Sample product 2", 3.20m, isActive: false);
        var (customer, customerId) = await app.CustomerAsync();
        var processing = await database.AddOrderAsync(customerId, active, "PROCESSING");
        var shipped = await database.AddOrderAsync(customerId, active, "SHIPPED");

        (Func<Task<Answer>> Request, Guid? Order, Guid? Product)[] functions =
        [
            (() => customer.SetStatusAsync(processing, "SHIPPED"), processing, null),
            (() => customer.SetStatusAsync(shipped, "DELIVERED"), shipped, null),
            (() => customer.PostAsync("/api/products", new { name = "Sample product 3", price = 1.00m }), null, null),
            (() => customer.SetPriceAsync(active, 12.00m), null, active),
            (() => customer.DeactivateAsync(active), null, active),
            (() => customer.ReactivateAsync(inactive), null, inactive),
        ];
        var expected = new List<(string?, object?, object?, object?)>();
        foreach (var (request, order, product) in functions)
        {
            var answer = (await request()).IsRefused(403, "not_allowed");
            expected.Add((answer.ReferenceNumber, customerId, order, product));
        }

        Assert.Equal(expected, (await database.AuditAsync("access_refused")).Select(entry =>
            ((string?)entry["reference_number"], entry["account_id"], entry["order_id"], entry["product_id"])));
        Assert.Equal(("PROCESSING", "SHIPPED"), (await database.StatusOfAsync(processing), await database.StatusOfAsync(shipped)));
        Assert.Equal(2, await database.CountAsync("products"));
        Assert.Equal(1, await database.CountAsync("products", "id = $1 AND price = 10.50 AND is_active", active));
        Assert.Equal(1, await database.CountAsync("products", "id = $1 AND price = 3.20 AND NOT is_active", inactive));
        Assert.Equal(processing, (await customer.ReadOrderAsync(processing)).IsOk().Id);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_091_Admin_places_or_cancels_an_order()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync();
        var customer = await database.AddAccountAsync("sample.user");
        var order = await database.AddOrderAsync(customer, product);
        var (admin, adminId) = await app.AdminAsync();

        (await admin.OrderAsync(null, (product, 1, 10.50m))).IsRefused(403, "not_allowed");
        (await admin.CancelAsync(order)).IsRefused(403, "not_allowed");

        Assert.Equal(1, await database.CountAsync("orders"));
        Assert.Equal("PENDING", await database.StatusOfAsync(order));
        var entries = await database.AuditAsync("access_refused");
        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry => Assert.Equal(adminId, entry["account_id"]));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_092_Closed_by_default()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using (var app = await TestApp.StartAsync(database))
        {
            var found = FunctionsOf(app);
            Assert.Equal(Functions, found.Order(StringComparer.Ordinal));
            Assert.Empty(WithoutRule(found));
            Assert.DoesNotContain(found, function => function.Contains("audit", StringComparison.OrdinalIgnoreCase));

            var (customer, customerId) = await app.CustomerAsync();
            var order = await database.AddOrderAsync(customerId, await database.AddProductAsync());
            foreach (var address in new[] { "/x", "/x.json" })
            {
                (await app.Visitor.GetAsync(address)).IsRefused(401, "not_signed_in");
                (await customer.GetAsync(address)).IsRefused(404, "not_found");
            }

            (await app.Visitor.SendAsync(HttpMethod.Delete, $"/api/orders/{order}")).IsRefused(401, "not_signed_in");
            (await customer.SendAsync(HttpMethod.Delete, $"/api/orders/{order}")).IsRefused(404, "not_found");
            Assert.Equal("PENDING", await database.StatusOfAsync(order));
        }

        await using var second = await TestDatabase.CreateAsync();
        await using var withAdded = await TestApp.StartAsync(second, options =>
            options.Services = services => services.AddTransient<IStartupFilter, AddedFunction>());
        Assert.Equal([$"GET {AddedRoute}: none"], WithoutRule(FunctionsOf(withAdded)));
        (await withAdded.Visitor.GetAsync(AddedRoute)).IsRefused(401, "not_signed_in");
        (await (await withAdded.CustomerAsync()).Caller.GetAsync(AddedRoute)).IsRefused(403, "not_allowed");
        (await (await withAdded.AdminAsync()).Caller.GetAsync(AddedRoute)).IsRefused(403, "not_allowed");
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_093_Order_of_somebody_else()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync();
        var (_, owner) = await app.CustomerAsync("first.user");
        var (other, otherId) = await app.CustomerAsync("second.user");
        var pending = await database.AddOrderAsync(owner, product);
        var processing = await database.AddOrderAsync(owner, product, "PROCESSING");
        var before = await database.QueryAsync("SELECT * FROM orders ORDER BY id");
        var marks = await MarksAsync(database);

        var bodies = new List<string>();
        foreach (var order in new[] { pending, processing, Guid.CreateVersion7() })
        {
            foreach (var request in new Func<Guid, Task<Answer>>[] { other.ReadOrderAsync, other.CancelAsync })
            {
                var answer = (await request(order)).IsRefused(404, "not_found");
                bodies.Add(answer.Text.Replace(answer.ReferenceNumber, "", StringComparison.Ordinal));
            }
        }

        Assert.Equal(6, bodies.Count);
        Assert.Single(bodies.Distinct());
        Assert.Equal(before, await database.QueryAsync("SELECT * FROM orders ORDER BY id"));
        // No row was even touched. An update without the owner that is rolled back later would leave its mark here.
        Assert.Equal(marks, await MarksAsync(database));
        Assert.Equal(
            new (object?, object?)[] { (pending, otherId), (pending, otherId), (processing, otherId), (processing, otherId) },
            (await database.AuditAsync("access_refused")).Select(entry => (entry["order_id"], entry["account_id"])));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_094_Own_orders_in_the_list()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync();
        var (first, firstId) = await app.CustomerAsync("first.user");
        var secondId = await database.AddAccountAsync("second.user");
        var (admin, _) = await app.AdminAsync();
        var own = new List<Guid>();
        for (var number = 0; number < 5; number++)
        {
            var id = await database.AddOrderAsync(number < 3 ? firstId : secondId, product);
            if (number < 3)
            {
                own.Add(id);
            }
        }

        Assert.Equal(own.Order(), (await IdsAsync(first, "/api/orders", 3)).Order());
        Assert.Equal(5, (await IdsAsync(admin, "/api/orders", 5)).Distinct().Count());

        await database.ExecuteAsync("UPDATE orders SET status = 'SHIPPED' WHERE id = ANY($1)", (object)own.Skip(1).ToArray());
        Assert.Equal([own[0]], await IdsAsync(first, "/api/orders?status=PENDING", 1));
    }

    /// <summary>The number of the last transaction that changed or locked each order, also if it was rolled back.</summary>
    private static Task<string> MarksAsync(TestDatabase database) =>
        database.ScalarAsync<string>("SELECT string_agg(id::text || ' ' || xmax::text, ', ' ORDER BY id) FROM orders");

    private static async Task<List<Guid>> IdsAsync(Caller caller, string path, int expectedTotal)
    {
        var page = (await caller.GetAsync(path)).IsOk().Json;
        Assert.Equal(expectedTotal, page.GetProperty("total").GetInt32());
        return [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())];
    }

    private static List<string> FunctionsOf(TestApp app) =>
    [
        .. app.Services.GetRequiredService<EndpointDataSource>().Endpoints.Cast<RouteEndpoint>().Select(endpoint =>
        {
            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
            var rules = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(rule => rule.Policy ?? "no name").ToList();
            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            {
                rules.Add("open");
            }

            return $"{(methods is null ? "DELETE,GET,POST,PUT,..." : string.Join(',', methods))} {endpoint.RoutePattern.RawText}: "
                + (rules.Count == 0 ? "none" : string.Join(" and ", rules));
        }),
    ];

    /// <summary>The check of the plan: a named permission, or one of the two open ones, or the one catch-all function.</summary>
    private static IEnumerable<string> WithoutRule(IEnumerable<string> functions) => functions.Where(function =>
        function[(function.LastIndexOf(':') + 2)..] switch
        {
            "products.read" or "products.manage" or "orders.place" or "orders.read" or "orders.cancel" or "orders.move" => false,
            "open" => function is not ("POST /api/accounts: open" or "POST /api/sessions: open"),
            "signed-in" => !function.Contains(" {*path}:", StringComparison.Ordinal),
            _ => true,
        });

    /// <summary>Somebody adds a function to the program and forgets its rule.</summary>
    private sealed class AddedFunction : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            ((IEndpointRouteBuilder)app.Properties["__EndpointRouteBuilder"]!).MapGet(AddedRoute, () => "open");
        };
    }
}
