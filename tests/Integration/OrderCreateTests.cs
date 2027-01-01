using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class OrderCreateTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_001_Order_with_two_products()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var p1 = await database.AddProductAsync("Sample product 1", 10.50m);
        var p2 = await database.AddProductAsync("Sample product 2", 3.20m);
        var (customer, customerId) = await app.CustomerAsync();

        var order = (await customer.OrderAsync(null, (p1, 2, 10.50m), (p2, 3, 3.20m))).IsCreated();

        Assert.Equal("PENDING", order.Json.GetProperty("status").GetString());
        Assert.NotEqual(Guid.Empty, order.Id);
        var address = order.Response.Headers.Location?.OriginalString;
        Assert.Equal($"/api/orders/{order.Id}", address);
        Assert.Equal(order.Text, (await customer.GetAsync(address!)).IsOk().Text);
        Assert.Equal(30.60m, order.Json.GetProperty("total").GetDecimal());
        Assert.Equal([21.00m, 9.60m], order.Json.GetProperty("lines").EnumerateArray().Select(line => line.GetProperty("lineTotal").GetDecimal()));

        var stored = Assert.Single(await database.QueryAsync("SELECT * FROM orders"));
        Assert.Equal((order.Id, customerId, "PENDING", 30.60m), ((Guid)stored["id"]!, (Guid)stored["customer_id"]!, (string)stored["status"]!, (decimal)stored["total"]!));
        var lines = await database.QueryAsync("SELECT product_id, quantity, unit_price FROM order_lines ORDER BY position");
        Assert.Equal([(p1, 2, 10.50m), (p2, 3, 3.20m)], lines.Select(line => ((Guid)line["product_id"]!, (int)line["quantity"]!, (decimal)line["unit_price"]!)));
    }
}
