using Npgsql;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class OrderRaceTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_066_Order_and_price_change()
    {
        await using var scene = await OrderScene.StartAsync();

        // a) The order has read both prices and waits before its first line. Both changes have to wait for the order.
        Task<Answer> order;
        Task<Answer>[] changes;
        await using (var hold = await Hold.AccountAsync(scene.Database, scene.CustomerId))
        {
            order = scene.Customer.OrderAsync(null, (scene.P1, 2, 10.50m), (scene.P2, 1, 3.20m));
            var orderConnection = await WaitAtInsertAsync(scene.Database, hold);
            changes = [scene.Admin.SetPriceAsync(scene.P1, 12.00m), scene.Admin.SetPriceAsync(scene.P2, 4.00m)];
            await Hold.WaitUntilBlockedAsync(scene.Database, orderConnection, 2);
        }

        var saved = (await order).IsCreated();
        Assert.Equal([(scene.P1, 2, 10.50m, 21.00m), (scene.P2, 1, 3.20m, 3.20m)], OrderScene.LinesOf(saved));
        Assert.Equal(24.20m, OrderScene.TotalOf(saved));
        Assert.Equal(saved.Text, (await scene.Customer.ReadOrderAsync(saved.Id)).IsOk().Text);
        Assert.All(await Task.WhenAll(changes), answer => answer.IsOk());
        Assert.Equal([12.00m, 4.00m], [await PriceAsync(scene, scene.P1), await PriceAsync(scene, scene.P2)]);

        // b) The price has been changed but not yet saved. The order waits and then sees the new price.
        (await scene.Admin.SetPriceAsync(scene.P1, 10.50m)).IsOk();
        var refused = await OrderBehindAsync(
            scene, () => scene.Admin.SetPriceAsync(scene.P1, 12.00m), () => scene.Customer.OrderAsync(null, (scene.P1, 2, 10.50m)));
        refused.IsRefused(409, "price_changed");
        Assert.Equal([(scene.P1, 12.00m, "INR")], OrderScene.ProductsOf(refused));
        await scene.HasOrdersAsync(1, 2);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_067_Order_and_deactivation()
    {
        await using var scene = await OrderScene.StartAsync();
        await using var secondInstance = await TestApp.StartAsync(scene.Database);

        // a)
        Task<Answer> order;
        Task<Answer> deactivation;
        await using (var hold = await Hold.AccountAsync(scene.Database, scene.CustomerId))
        {
            order = scene.Customer.OrderAsync(null, (scene.P1, 2, 10.50m), (scene.P2, 1, 3.20m));
            var orderConnection = await WaitAtInsertAsync(scene.Database, hold);
            deactivation = scene.Admin.DeactivateAsync(scene.P1);
            await Hold.WaitUntilBlockedAsync(scene.Database, orderConnection, 1);
        }

        var saved = (await order).IsCreated();
        Assert.False((await deactivation).IsOk().Json.GetProperty("isActive").GetBoolean());
        var read = (await scene.Customer.ReadOrderAsync(saved.Id)).IsOk();
        Assert.Equal(saved.Text, read.Text);
        Assert.Equal(24.20m, OrderScene.TotalOf(read));

        // b)
        (await scene.Admin.ReactivateAsync(scene.P1)).IsOk();
        var refused = await OrderBehindAsync(
            scene, () => scene.Admin.DeactivateAsync(scene.P1),
            () => scene.Customer.OrderAsync(null, (scene.P2, 1, 3.20m), (scene.P1, 2, 10.50m)));
        refused.IsRefused(409, "product_not_active");
        Assert.Equal([(scene.P1, null, null)], OrderScene.ProductsOf(refused));
        await scene.HasOrdersAsync(1, 2);

        // The deactivation is confirmed, so the second instance refuses too.
        var elsewhere = secondInstance.Visitor.WithToken(scene.Customer.Token);
        refused = (await elsewhere.OrderAsync(null, (scene.P1, 1, 10.50m))).IsRefused(409, "product_not_active");
        Assert.Equal([(scene.P1, null, null)], OrderScene.ProductsOf(refused));
        await scene.HasOrdersAsync(1, 2);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_068_Two_orders_with_the_products_in_opposite_order()
    {
        await using var scene = await OrderScene.StartAsync();
        await scene.Database.ExecuteAsync("DELETE FROM products");
        var p2 = await scene.Database.AddProductAsync("Sample B", 3.20m, id: new Guid("0198c0de-0000-7000-8000-0000000000b2"));
        var p1 = await scene.Database.AddProductAsync("Sample A", 10.50m, id: new Guid("0198c0de-0000-7000-8000-0000000000a1"));
        await scene.Database.ExecuteAsync("ANALYZE products");

        Task<Answer> orderB;
        Task<Answer> orderA;
        await using (var hold = await Hold.ProductAsync(scene.Database, p1))
        {
            orderB = scene.Customer.OrderAsync(null, (p2, 1, 3.20m), (p1, 1, 10.50m));
            await hold.WaitForAsync(1);

            // Throws if somebody holds P2: then B has locked it although it still waits for P1.
            await using (await Hold.TakeAsync(scene.Database, "SELECT 1 FROM products WHERE id = $1 FOR UPDATE NOWAIT", p2))
            {
            }

            orderA = scene.Customer.OrderAsync(null, (p1, 1, 10.50m), (p2, 1, 3.20m));
            await hold.WaitForAsync(2);
        }

        Assert.Equal([(p2, 1, 3.20m, 3.20m), (p1, 1, 10.50m, 10.50m)], OrderScene.LinesOf((await orderB).IsCreated()));
        Assert.Equal([(p1, 1, 10.50m, 10.50m), (p2, 1, 3.20m, 3.20m)], OrderScene.LinesOf((await orderA).IsCreated()));
        await scene.HasOrdersAsync(2, 4);
    }

    /// <summary>Orders only share the locks of their products. Otherwise all orders of one product would be saved one after the other.</summary>
    [Fact(Timeout = Limit.Normal)]
    public async Task Two_orders_of_one_product_do_not_wait_for_each_other()
    {
        await using var scene = await OrderScene.StartAsync();
        var (other, _) = await scene.App.CustomerAsync("second.user");
        Task<Answer> waiting;
        await using (var hold = await Hold.AccountAsync(scene.Database, scene.CustomerId))
        {
            waiting = scene.Customer.OrderAsync(null, (scene.P1, 1, 10.50m));
            await WaitAtInsertAsync(scene.Database, hold);
            (await other.OrderAsync(null, (scene.P1, 1, 10.50m))).IsCreated();
            await scene.HasOrdersAsync(1, 1);
        }

        (await waiting).IsCreated();
        await scene.HasOrdersAsync(2, 2);
    }

    /// <summary>Waits until the order stands at the insert of its own row, and gives its connection.</summary>
    private static async Task<int> WaitAtInsertAsync(TestDatabase database, Hold hold)
    {
        var connection = Assert.Single(await hold.WaitForAsync(1));
        var statement = await database.ScalarAsync<string>("SELECT query FROM pg_stat_activity WHERE pid = $1", connection);
        Assert.Contains("INSERT INTO orders", statement, StringComparison.Ordinal);
        return connection;
    }

    /// <summary>Stops the change of the Admin right before its commit, starts the order, sees it waiting for the change, and lets go.</summary>
    private static async Task<Answer> OrderBehindAsync(OrderScene scene, Func<Task<Answer>> change, Func<Task<Answer>> order)
    {
        var gate = new Gate();
        var changing = 0;
        scene.App.Faults.BeforeCommit = connection =>
        {
            scene.App.Faults.BeforeCommit = null;
            changing = ((NpgsqlConnection)connection).ProcessID;
            return gate.StopHereAsync();
        };
        var changeAnswer = change();
        await gate.ReachedAsync();
        var orderAnswer = order();
        try
        {
            await Hold.WaitUntilBlockedAsync(scene.Database, changing, 1);
        }
        finally
        {
            gate.Open();
        }

        (await changeAnswer).IsOk();
        return await orderAnswer;
    }

    private static Task<decimal> PriceAsync(OrderScene scene, Guid product) =>
        scene.Database.ScalarAsync<decimal>("SELECT price FROM products WHERE id = $1", product);
}
