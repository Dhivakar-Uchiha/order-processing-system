using System.Text.Json;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class OrderRuleTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_002_Orders_that_are_not_valid()
    {
        await using var scene = await OrderScene.StartAsync();
        var (p1, p2) = (scene.P1, scene.P2);
        var unknown = Guid.CreateVersion7();

        async Task RefusedAsync(string body, string field, string rule)
        {
            var answer = (await scene.Customer.PostAsync("/api/orders", body)).IsInvalid(field);
            Assert.Contains(rule, answer.RuleOf(field), StringComparison.Ordinal);
            await scene.HasOrdersAsync(0, 0);
        }

        string Line(Guid product, string quantity, string price = "10.50") =>
            $$"""{"productId":"{{product}}","quantity":{{quantity}},"expectedPrice":{{price}}}""";

        await RefusedAsync("""{"lines":[]}""", "lines", "at least one line");
        foreach (var quantity in new[] { "0", "-1", "1001" })
        {
            await RefusedAsync($$"""{"lines":[{{Line(p1, quantity)}}]}""", "lines[0].quantity", "whole number from 1 to 1000");
        }

        await RefusedAsync($$"""{"lines":[{{Line(p1, "1.5")}}]}""", "lines[0].quantity", "whole number");
        await RefusedAsync($$"""{"lines":[{{Line(p1, "1")}},{{Line(p1, "2")}}]}""", "lines[1].productId", "one line only");
        await RefusedAsync($$"""{"lines":[{"productId":"{{p1}}","quantity":1}]}""", "lines[0].expectedPrice", "is missing");

        var half = (await scene.Customer.OrderAsync(null, (p1, 1, 10.50m), (unknown, 1, 10.50m))).IsRefused(400, "unknown_product");
        Assert.Equal([(unknown, null, null)], OrderScene.ProductsOf(half));
        await scene.HasOrdersAsync(0, 0);

        // Every wrong field is named, and the expected price is never rounded.
        (await scene.Customer.PostAsync("/api/orders",
            $$"""{"lines":[{{Line(p1, "0")}},{"productId":"{{p2}}","quantity":1}]}"""))
            .IsInvalid("lines[0].quantity", "lines[1].expectedPrice");
        (await scene.Customer.PostAsync("/api/orders", $$"""{"lines":[{{Line(p1, "1", "10.504")}}]}""")).IsInvalid("lines[0].expectedPrice");
        await scene.HasOrdersAsync(0, 0);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_003_100_and_101_lines()
    {
        await using var scene = await OrderScene.StartAsync();
        var products = await OrderScene.AddProductsAsync(scene.Database, 101, 1.00m);

        (await scene.Customer.OrderAsync(null, [.. products.Take(100).Select(id => (id, 1, 1.00m))])).IsCreated();
        var refused = (await scene.Customer.OrderAsync(null, [.. products.Select(id => (id, 1, 1.00m))])).IsInvalid("lines");
        Assert.Contains("100", refused.RuleOf("lines"), StringComparison.Ordinal);
        await scene.HasOrdersAsync(1, 100);
        (await scene.Customer.OrderAsync(null, (products[0], 1_000, 1.00m))).IsCreated();
        await scene.HasOrdersAsync(2, 101);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_004_Expected_price_differs()
    {
        await using var scene = await OrderScene.StartAsync(price1: 12.00m, price2: 3.20m);
        (Guid, decimal?, string?) p1 = (scene.P1, 12.00m, "INR");
        (Guid, decimal?, string?) p2 = (scene.P2, 3.20m, "INR");
        (decimal First, decimal Second, (Guid, decimal?, string?)[] Named)[] cases =
        [
            (10.50m, 3.20m, [p1]),
            (0.01m, 3.20m, [p1]),
            (12.00m, 3.00m, [p2]),
            (10.50m, 3.00m, [p1, p2]),
            (13.00m, 3.20m, [p1]),
            (13.00m, 3.00m, [p1, p2]),
        ];

        foreach (var (first, second, named) in cases)
        {
            var refused = (await scene.Customer.OrderAsync(null, (scene.P1, 1, first), (scene.P2, 1, second))).IsRefused(409, "price_changed");
            Assert.Equal(named, OrderScene.ProductsOf(refused));
            await scene.HasOrdersAsync(0, 0);
        }

        var order = (await scene.Customer.OrderAsync(null, (scene.P1, 1, 12.00m), (scene.P2, 1, 3.20m))).IsCreated();
        Assert.Equal([(scene.P1, 1, 12.00m, 12.00m), (scene.P2, 1, 3.20m, 3.20m)], OrderScene.LinesOf(order));
        await scene.HasOrdersAsync(1, 2);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_005_A_later_price_does_not_change_an_old_order()
    {
        await using var scene = await OrderScene.StartAsync();
        var first = (await scene.Customer.OrderAsync(null, (scene.P1, 2, 10.50m))).IsCreated();
        (await scene.Admin.SetPriceAsync(scene.P1, 12.00m)).IsOk();

        var read = (await scene.Customer.ReadOrderAsync(first.Id)).IsOk();
        Assert.Equal([(scene.P1, 2, 10.50m, 21.00m)], OrderScene.LinesOf(read));
        Assert.Equal(21.00m, OrderScene.TotalOf(read));

        var second = (await scene.Customer.OrderAsync(null, (scene.P1, 1, 12.00m))).IsCreated();
        Assert.Equal([(scene.P1, 1, 12.00m, 12.00m)], OrderScene.LinesOf(second));
        Assert.Equal(12.00m, OrderScene.TotalOf(second));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_006_Deactivated_product_in_an_order()
    {
        await using var scene = await OrderScene.StartAsync();
        var (p1, p2) = (scene.P1, scene.P2);
        (await scene.Admin.DeactivateAsync(p2)).IsOk();

        var refused = (await scene.Customer.OrderAsync(null, (p1, 1, 10.50m), (p2, 1, 3.20m))).IsRefused(409, "product_not_active");
        Assert.Equal([(p2, null, null)], OrderScene.ProductsOf(refused));
        await scene.HasOrdersAsync(0, 0);

        // The checks run in a fixed order: unknown first, then not active, then the price.
        (await scene.Admin.SetPriceAsync(p1, 12.00m)).IsOk();
        var p3 = await scene.Database.AddProductAsync("Sample product 3", isActive: false);
        var (x, y) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        refused = (await scene.Customer.OrderAsync(
            null, (p1, 1, 10.50m), (p2, 1, 3.20m), (p3, 1, 10.50m), (x, 1, 1.00m), (y, 1, 1.00m))).IsRefused(400, "unknown_product");
        Assert.Equal([(x, null, null), (y, null, null)], OrderScene.ProductsOf(refused));
        refused = (await scene.Customer.OrderAsync(null, (p1, 1, 10.50m), (p2, 1, 3.20m), (p3, 1, 10.50m))).IsRefused(409, "product_not_active");
        Assert.Equal([(p2, null, null), (p3, null, null)], OrderScene.ProductsOf(refused));
        await scene.HasOrdersAsync(0, 0);
    }
}

public sealed class OrderLimitSettingTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_007_Own_limits_for_lines_and_quantity()
    {
        await using var scene = await OrderScene.StartAsync(configure: options =>
        {
            options.Settings["MaxOrderLines"] = "5";
            options.Settings["MaxLineQuantity"] = "10";
        });
        var products = await OrderScene.AddProductsAsync(scene.Database, 6, 1.00m);

        (await scene.Customer.OrderAsync(null, [.. products.Take(5).Select(id => (id, 1, 1.00m))])).IsCreated();
        (await scene.Customer.OrderAsync(null, (products[0], 10, 1.00m))).IsCreated();
        await scene.HasOrdersAsync(2, 6);

        var tooManyLines = (await scene.Customer.OrderAsync(null, [.. products.Select(id => (id, 1, 1.00m))])).IsInvalid("lines");
        Assert.Matches(@"\b5\b", tooManyLines.RuleOf("lines"));
        var tooMuch = (await scene.Customer.OrderAsync(null, (products[0], 11, 1.00m))).IsInvalid("lines[0].quantity");
        Assert.Matches(@"\b10\b", tooMuch.RuleOf("lines[0].quantity"));
        await scene.HasOrdersAsync(2, 6);
    }
}

public sealed class OrderLowerLimitTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_008_A_lower_limit_leaves_saved_orders_valid()
    {
        await using var database = await TestDatabase.CreateAsync();
        (Guid, int, decimal)[] lines;
        Guid orderId;
        await using (var app = await TestApp.StartAsync(database))
        {
            lines = [.. (await OrderScene.AddProductsAsync(database, 10, 1.00m)).Select(id => (id, 1, 1.00m))];
            var (customer, _) = await app.CustomerAsync();
            orderId = (await customer.OrderAsync("K1", lines)).IsCreated().Id;
        }

        await using var again = await TestApp.StartAsync(database, options => options.Settings["MaxOrderLines"] = "5");
        var sameCustomer = await again.Visitor.SignInAsync("sample.user");
        var (admin, _) = await again.AdminAsync();

        Assert.Equal(10, OrderScene.LinesOf((await sameCustomer.ReadOrderAsync(orderId)).IsOk()).Length);
        Assert.Equal(1, await again.RunJobAsync());
        Assert.Equal("PROCESSING", OrderScene.StatusOf((await sameCustomer.ReadOrderAsync(orderId)).IsOk()));
        Assert.Equal("SHIPPED", OrderScene.StatusOf((await admin.SetStatusAsync(orderId, "SHIPPED")).IsOk()));
        Assert.Equal(orderId, (await sameCustomer.OrderAsync("K1", lines)).IsOk().Id);
        Assert.Equal(1, await database.CountAsync("orders"));
    }
}

public sealed class OrderHighestTotalTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_009_Highest_possible_total()
    {
        await using var scene = await OrderScene.StartAsync(configure: options =>
        {
            options.Settings["MaxOrderLines"] = "500";
            options.Settings["MaxLineQuantity"] = "100000";
        });
        var products = await OrderScene.AddProductsAsync(scene.Database, 500, 99_999.99m);

        var order = (await scene.Customer.OrderAsync(null, [.. products.Select(id => (id, 100_000, 99_999.99m))])).IsCreated();

        Assert.Equal("4999999500000.00", order.Json.GetProperty("total").GetRawText());
        Assert.Equal("4999999500000.00", await scene.Database.ScalarAsync<string>("SELECT total::text FROM orders"));
    }
}

public sealed class OrderCurrencyTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_010_The_currency_is_shown_everywhere()
    {
        foreach (var currency in new[] { "INR", "SGD", "EUR" })
        {
            await using var scene = await OrderScene.StartAsync(configure: options => options.Settings["CurrencyCode"] = currency);

            var products = (await scene.Customer.GetAsync("/api/products")).IsOk();
            var order = (await scene.Customer.OrderAsync(null, (scene.P1, 1, 10.50m), (scene.P2, 2, 3.20m))).IsCreated();
            var read = (await scene.Customer.ReadOrderAsync(order.Id)).IsOk();
            var list = (await scene.Customer.GetAsync("/api/orders")).IsOk();
            var refused = (await scene.Customer.OrderAsync(null, (scene.P1, 1, 9.00m))).IsRefused(409, "price_changed");

            Assert.All(OrderScene.ItemsOf(products), item => HasCurrency(item, currency));
            Assert.Equal(2, OrderScene.ItemsOf(products).Count);
            HasCurrency(order.Json, currency);
            HasCurrency(read.Json, currency);
            HasCurrency(Assert.Single(OrderScene.ItemsOf(list)), currency);
            HasCurrency(refused.Json.GetProperty("products")[0], currency);

            // Two decimals in the text itself, because a number hides them.
            Assert.Contains("\"unitPrice\":10.50,", order.Text, StringComparison.Ordinal);
            Assert.Contains("\"lineTotal\":6.40}", order.Text, StringComparison.Ordinal);
            Assert.Contains("\"total\":16.90,", read.Text, StringComparison.Ordinal);
            Assert.Contains("\"total\":16.90,", list.Text, StringComparison.Ordinal);
            Assert.Contains("\"currentPrice\":10.50,", refused.Text, StringComparison.Ordinal);
        }
    }

    private static void HasCurrency(JsonElement json, string currency) =>
        Assert.Equal(currency, json.GetProperty("currency").GetString());
}
