using System.Text.Json;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class ProductTests
{
    private static readonly string[] ProductFields = ["id", "name", "price", "currency", "isActive"];
    private static readonly string[] PageFields = ["items", "page", "pageSize", "total"];

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_056_Products_for_customer_and_Admin()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var active = new[]
        {
            (Id: await database.AddProductAsync("Sample product 1", 10.50m), Name: "Sample product 1", Price: 10.50m),
            (Id: await database.AddProductAsync("Sample product 2", 3.20m), Name: "Sample product 2", Price: 3.20m),
            (Id: await database.AddProductAsync("Sample product 3", 99_999.99m), Name: "Sample product 3", Price: 99_999.99m),
        };
        var deactivated = await database.AddProductAsync("Sample product 4", 7.00m, isActive: false);
        var (customer, _) = await app.CustomerAsync();
        var (admin, _) = await app.AdminAsync();

        var seenByCustomer = (await customer.GetAsync("/api/products")).IsOk();
        var seenByAdmin = (await admin.GetAsync("/api/products")).IsOk();

        Assert.Equal(PageFields, Answer.FieldsOf(seenByCustomer.Json));
        Assert.All(Items(seenByCustomer), item => Assert.Equal(ProductFields, Answer.FieldsOf(item)));
        Assert.Equal(active, Items(seenByCustomer).Select(item => (IdOf(item), NameOf(item), PriceOf(item))));
        Assert.All(Items(seenByCustomer), item => Assert.True(item.GetProperty("isActive").GetBoolean()));
        Assert.Equal(3, seenByCustomer.Json.GetProperty("total").GetInt32());

        Assert.Equal(4, seenByAdmin.Json.GetProperty("total").GetInt32());
        Assert.Equal([.. active.Select(product => product.Id), deactivated], Items(seenByAdmin).Select(IdOf));
        Assert.Equal([true, true, true, false], Items(seenByAdmin).Select(item => item.GetProperty("isActive").GetBoolean()));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_057_Pages_of_products()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);

        // Without the index, because it ends with the ID, and the order would be right by luck.
        await database.ExecuteAsync("DROP INDEX ix_products_name_id");

        // The 20th and the 21st have the same name. The one with the higher ID is written first.
        var lower = new Guid("00000000-0000-7000-8000-000000000001");
        var higher = new Guid("00000000-0000-7000-8000-000000000002");
        await database.AddProductAsync("Item 20", id: higher);
        for (var number = 25; number >= 1; number--)
        {
            if (number != 21)
            {
                await database.AddProductAsync($"Item {number:00}", id: number == 20 ? lower : null);
            }
        }

        foreach (var letter in "edcba")
        {
            await database.AddProductAsync($"Item 00{letter}", isActive: false);
        }

        var (customer, _) = await app.CustomerAsync();
        var (admin, _) = await app.AdminAsync();

        var first = (await customer.GetAsync("/api/products")).IsOk();
        var second = (await customer.GetAsync("/api/products?page=2")).IsOk();
        Assert.Equal((20, 5), (Items(first).Count, Items(second).Count));
        Assert.All([first, second], page => Assert.Equal(25, page.Json.GetProperty("total").GetInt32()));
        Assert.Equal((1, 2), (first.Json.GetProperty("page").GetInt32(), second.Json.GetProperty("page").GetInt32()));
        Assert.Equal(20, second.Json.GetProperty("pageSize").GetInt32());
        string[] names =
        [
            "Item 01", "Item 02", "Item 03", "Item 04", "Item 05", "Item 06", "Item 07", "Item 08", "Item 09", "Item 10", "Item 11", "Item 12",
            "Item 13", "Item 14", "Item 15", "Item 16", "Item 17", "Item 18", "Item 19", "Item 20", "Item 20", "Item 22", "Item 23", "Item 24", "Item 25",
        ];
        Assert.Equal(names, Items(first).Concat(Items(second)).Select(NameOf));
        Assert.Equal((lower, higher), (IdOf(Items(first)[^1]), IdOf(Items(second)[0])));
        Assert.Equal(25, Items(first).Concat(Items(second)).Select(IdOf).Distinct().Count());

        var firstOfAdmin = (await admin.GetAsync("/api/products?page=1")).IsOk();
        var secondOfAdmin = (await admin.GetAsync("/api/products?page=2")).IsOk();
        Assert.Equal((20, 10), (Items(firstOfAdmin).Count, Items(secondOfAdmin).Count));
        Assert.All([firstOfAdmin, secondOfAdmin], page => Assert.Equal(30, page.Json.GetProperty("total").GetInt32()));
        Assert.Equal(30, Items(firstOfAdmin).Concat(Items(secondOfAdmin)).Select(IdOf).Distinct().Count());

        foreach (var size in new[] { "0", "101" })
        {
            var answer = (await customer.GetAsync($"/api/products?pageSize={size}")).IsInvalid("pageSize");
            Assert.Equal("whole number from 1 to 100", answer.RuleOf("pageSize"));
        }

        foreach (var page in new[] { "0", "-1", "abc" })
        {
            var answer = (await customer.GetAsync($"/api/products?page={page}")).IsInvalid("page");
            Assert.Equal("whole number from 1", answer.RuleOf("page"));
        }
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_058_Create_a_product()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var (customer, _) = await app.CustomerAsync();
        var (admin, _) = await app.AdminAsync();
        (string Name, decimal Price)[] wanted =
        [
            ("Sample product", 10.50m), ("Sample product", 10.50m), ("Lowest price", 0.01m), ("Highest price", 99_999.99m),
            ("A", 1.00m), (new string('n', 100), 2.00m),
        ];

        var created = new List<(Guid Id, string Name, decimal Price)>();
        foreach (var (name, price) in wanted)
        {
            var product = (await admin.PostAsync("/api/products", new { name, price })).IsCreated();
            Assert.Equal(ProductFields, Answer.FieldsOf(product.Json));
            Assert.True(product.Json.GetProperty("isActive").GetBoolean());
            Assert.Equal((name, price), (NameOf(product.Json), PriceOf(product.Json)));
            created.Add((product.Id, name, price));
        }

        Assert.Equal(created.Count, created.Select(product => product.Id).Distinct().Count());
        var found = Items((await customer.GetAsync("/api/products")).IsOk());
        Assert.Equal(created.OrderBy(product => product.Id), found.Select(item => (IdOf(item), NameOf(item), PriceOf(item))).OrderBy(item => item.Item1));

        var whole = (await admin.PostAsync("/api/products", """{"name":"Whole price","price":12}""")).IsCreated();
        Assert.Contains("\"price\":12.00,", whole.Text, StringComparison.Ordinal);
        var changed = (await admin.PutAsync($"/api/products/{whole.Id}/price", """{"price":10.5}""")).IsOk();
        Assert.Contains("\"price\":10.50,", changed.Text, StringComparison.Ordinal);
        Assert.Contains($"{{\"id\":\"{whole.Id}\",\"name\":\"Whole price\",\"price\":10.50,", (await customer.GetAsync("/api/products")).Text, StringComparison.Ordinal);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_059_Wrong_price_or_name()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync("Sample product 1", 10.50m);
        var (admin, _) = await app.AdminAsync();
        const string PriceRule = "number from 0.01 to 99999.99 with at most two decimals";

        foreach (var price in new[] { "0", "-1", "10.555", "100000" })
        {
            var create = (await admin.PostAsync("/api/products", $$"""{"name":"Sample product 2","price":{{price}}}""")).IsInvalid("price");
            Assert.Equal(PriceRule, create.RuleOf("price"));
            var change = (await admin.PutAsync($"/api/products/{product}/price", $$"""{"price":{{price}}}""")).IsInvalid("price");
            Assert.Equal(PriceRule, change.RuleOf("price"));
        }

        foreach (var name in new[] { "", new string('n', 101), "a\\u0000b" })
        {
            var create = (await admin.PostAsync("/api/products", $$"""{"name":"{{name}}","price":1.00}""")).IsInvalid("name");
            Assert.Equal("1 to 100 characters", create.RuleOf("name"));
        }

        var stored = Assert.Single(await database.QueryAsync("SELECT id, price FROM products"));
        Assert.Equal((product, 10.50m), ((Guid)stored["id"]!, (decimal)stored["price"]!));
        Assert.Empty(await database.AuditAsync("product_created", "product_price_changed"));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_060_Unknown_product()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        await database.AddProductAsync("Sample product 1", 10.50m);
        var (admin, _) = await app.AdminAsync();

        foreach (var id in new[] { Guid.NewGuid().ToString(), "abc" })
        {
            (await admin.PutAsync($"/api/products/{id}/price", new { price = 12.00m })).IsRefused(404, "not_found");
            (await admin.PostAsync($"/api/products/{id}/deactivate")).IsRefused(404, "not_found");
            (await admin.PostAsync($"/api/products/{id}/reactivate")).IsRefused(404, "not_found");
        }

        Assert.Equal(1, await database.CountAsync("products", "price = 10.50 AND is_active"));
        Assert.Empty(await database.AuditAsync("product_price_changed", "product_deactivated", "product_reactivated"));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_061_Deactivate_and_reactivate_also_twice()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync("Sample product 1", 10.50m);
        var (customer, _) = await app.CustomerAsync();
        var (admin, _) = await app.AdminAsync();

        async Task ChangedAsync(Task<Answer> request, bool isActive, decimal price, params string[] entries)
        {
            var answer = (await request).IsOk();
            Assert.Equal((isActive, price), (answer.Json.GetProperty("isActive").GetBoolean(), PriceOf(answer.Json)));
            Assert.Equal(1, await database.CountAsync("products", "is_active = $1 AND price = $2", isActive, price));
            Assert.Equal(entries, (await database.AuditAsync("product_deactivated", "product_price_changed", "product_reactivated")).Select(entry => entry["kind"]));
        }

        await ChangedAsync(admin.DeactivateAsync(product), false, 10.50m, "product_deactivated");
        Assert.Empty(Items((await customer.GetAsync("/api/products")).IsOk()));
        (await customer.OrderAsync(null, (product, 1, 10.50m))).IsRefused(409, "product_not_active");
        await ChangedAsync(admin.DeactivateAsync(product), false, 10.50m, "product_deactivated");

        await ChangedAsync(admin.SetPriceAsync(product, 12.00m), false, 12.00m, "product_deactivated", "product_price_changed");
        await ChangedAsync(admin.SetPriceAsync(product, 12.00m), false, 12.00m, "product_deactivated", "product_price_changed");

        string[] all = ["product_deactivated", "product_price_changed", "product_reactivated"];
        await ChangedAsync(admin.ReactivateAsync(product), true, 12.00m, all);
        await ChangedAsync(admin.ReactivateAsync(product), true, 12.00m, all);
        Assert.Equal(product, IdOf(Assert.Single(Items((await customer.GetAsync("/api/products")).IsOk()))));
        var order = (await customer.OrderAsync(null, (product, 1, 12.00m))).IsCreated();
        Assert.Equal(12.00m, order.Json.GetProperty("total").GetDecimal());
    }

    private static List<JsonElement> Items(Answer page) => [.. page.Json.GetProperty("items").EnumerateArray()];

    private static Guid IdOf(JsonElement product) => product.GetProperty("id").GetGuid();

    private static string NameOf(JsonElement product) => product.GetProperty("name").GetString()!;

    private static decimal PriceOf(JsonElement product) => product.GetProperty("price").GetDecimal();
}
