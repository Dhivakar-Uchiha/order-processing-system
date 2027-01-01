using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

/// <summary>Found by the security review: capital letters in the address must not hide from the audit log what was refused (SEC-006).</summary>
public sealed class RefusedAccessPathTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task The_audit_entry_names_the_target_however_the_address_is_written()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync();
        var (customer, customerId) = await app.CustomerAsync();
        var order = await database.AddOrderAsync(customerId, product, "PROCESSING");

        (await customer.PutAsync($"/API/Orders/{order}/status", new { status = "SHIPPED" })).IsRefused(403, "not_allowed");
        (await customer.PutAsync($"/api/PRODUCTS/{product}/price", new { price = 1.00m })).IsRefused(403, "not_allowed");

        var refused = (await database.AuditAsync()).Where(entry => (string)entry["kind"]! == "access_refused").ToArray();
        Assert.Equal([order, null], refused.Select(entry => (Guid?)entry["order_id"]));
        Assert.Equal([null, product], refused.Select(entry => (Guid?)entry["product_id"]));
    }
}
