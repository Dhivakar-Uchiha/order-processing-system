using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

/// <summary>Two changes of one product at the same moment (BR-015).</summary>
public sealed class ProductRaceTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_063_Two_price_changes_at_the_same_moment()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync("Sample product 1", 10.50m);
        var (admin, _) = await app.AdminAsync();

        var hold = await Hold.ProductAsync(database, product);
        await using (hold)
        {
            var first = admin.SetPriceAsync(product, 11.00m);
            await hold.WaitForAsync(1);
            var second = admin.SetPriceAsync(product, 12.00m);
            await hold.WaitForAsync(2);
            await hold.ReleaseAsync();
            (await first).IsOk();
            (await second).IsOk();
        }

        var entries = await database.AuditAsync("product_price_changed");
        Assert.Equal(2, entries.Count);
        Assert.Equal(10.50m, entries[0]["old_price"]);
        Assert.Equal(entries[0]["new_price"], entries[1]["old_price"]);
        Assert.Equal(new object[] { 11.00m, 12.00m }, entries.Select(entry => entry["new_price"]!).Order());
        Assert.Equal(entries[1]["new_price"], await database.ScalarAsync<decimal>("SELECT price FROM products WHERE id = $1", product));
    }

    [Theory(Timeout = Limit.Normal)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TC_064_Price_and_deactivation_at_the_same_moment(bool priceFirst)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync("Sample product 1", 10.50m);
        var (admin, _) = await app.AdminAsync();

        var hold = await Hold.ProductAsync(database, product);
        await using (hold)
        {
            Func<Task<Answer>>[] requests = [() => admin.SetPriceAsync(product, 12.00m), () => admin.DeactivateAsync(product)];
            var first = requests[priceFirst ? 0 : 1]();
            await hold.WaitForAsync(1);
            var second = requests[priceFirst ? 1 : 0]();
            await hold.WaitForAsync(2);
            await hold.ReleaseAsync();
            (await first).IsOk();
            (await second).IsOk();
        }

        var stored = Assert.Single(await database.QueryAsync("SELECT price, is_active FROM products"));
        Assert.Equal((12.00m, false), ((decimal)stored["price"]!, (bool)stored["is_active"]!));
    }
}
