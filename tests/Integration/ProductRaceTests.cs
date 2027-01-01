using Npgsql;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

/// <summary>Changes of one product at the same moment (BR-015), and their place in the queue with orders (BR-018).</summary>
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
        Assert.Equal((10.50m, 11.00m), ((decimal)entries[0]["old_price"]!, (decimal)entries[0]["new_price"]!));
        Assert.Equal((11.00m, 12.00m), ((decimal)entries[1]["old_price"]!, (decimal)entries[1]["new_price"]!));
        Assert.Equal(12.00m, await database.ScalarAsync<decimal>("SELECT price FROM products WHERE id = $1", product));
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

    /// <summary>Without the queue lock the new order would pass the change, and a stream of orders could hold it up until it is refused.</summary>
    [Fact(Timeout = Limit.Normal)]
    public async Task A_new_order_waits_behind_a_price_change_that_waits_for_an_older_order()
    {
        await using var scene = await OrderScene.StartAsync();
        var (newCustomer, _) = await scene.App.CustomerAsync("second.user");

        Task<Answer> olderOrder;
        Task<Answer> change;
        Task<Answer> newOrder;
        await using (var hold = await Hold.AccountAsync(scene.Database, scene.CustomerId))
        {
            olderOrder = scene.Customer.OrderAsync(null, (scene.P1, 1, 10.50m));
            var olderConnection = Assert.Single(await hold.WaitForAsync(1));
            change = scene.Admin.SetPriceAsync(scene.P1, 12.00m);
            var changeConnection = Assert.Single(await Hold.WaitUntilBlockedAsync(scene.Database, olderConnection, 1));
            newOrder = newCustomer.OrderAsync(null, (scene.P1, 1, 10.50m));
            await Hold.WaitUntilBlockedAsync(scene.Database, changeConnection, 1);
        }

        (await olderOrder).IsCreated();
        (await change).IsOk();
        var refused = (await newOrder).IsRefused(409, "price_changed");
        Assert.Equal([(scene.P1, 12.00m, "INR")], OrderScene.ProductsOf(refused));
        await scene.HasOrdersAsync(1, 1);
    }

    /// <summary>The queue lock only makes the queue fair. The test knows nothing of it, so only the row lock can refuse it.</summary>
    [Fact(Timeout = Limit.Normal)]
    public async Task An_order_holds_the_rows_of_its_products_themselves()
    {
        await using var scene = await OrderScene.StartAsync();
        Task<Answer> order;
        await using (var hold = await Hold.AccountAsync(scene.Database, scene.CustomerId))
        {
            order = scene.Customer.OrderAsync(null, (scene.P1, 1, 10.50m), (scene.P2, 1, 3.20m));
            await hold.WaitForAsync(1);
            foreach (var product in new[] { scene.P1, scene.P2 })
            {
                var refusal = await Assert.ThrowsAsync<PostgresException>(() => scene.Database.ExecuteAsync(
                    "SELECT 1 FROM products WHERE id = $1 FOR UPDATE NOWAIT", product));
                Assert.Equal(PostgresErrorCodes.LockNotAvailable, refusal.SqlState);
            }
        }

        (await order).IsCreated();
    }

    /// <summary>The other change takes no queue lock. Only the row lock lets this one see the price that it really replaces.</summary>
    [Fact(Timeout = Limit.Normal)]
    public async Task A_price_change_reads_the_old_price_under_the_row_lock_itself()
    {
        await using var scene = await OrderScene.StartAsync();
        Task<Answer> change;
        await using (var other = await Hold.TakeAsync(scene.Database, "UPDATE products SET price = 11.00 WHERE id = $1", scene.P1))
        {
            change = scene.Admin.SetPriceAsync(scene.P1, 12.00m);
            await other.WaitForAsync(1);
            await other.CommitAsync();
        }

        (await change).IsOk();
        var entry = Assert.Single(await scene.Database.AuditAsync("product_price_changed"));
        Assert.Equal((11.00m, 12.00m), ((decimal)entry["old_price"]!, (decimal)entry["new_price"]!));
    }
}
