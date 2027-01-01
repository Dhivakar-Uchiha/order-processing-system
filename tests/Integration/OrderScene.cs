using System.Text.Json;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

/// <summary>The start of most cases about orders: two products, a customer and the Admin, all signed in.</summary>
internal sealed class OrderScene : IAsyncDisposable
{
    private static readonly string[] SummaryFields = ["id", "status", "currency", "total", "createdAt", "updatedAt"];
    private static readonly string[] LineFields = ["productId", "productName", "quantity", "unitPrice", "lineTotal"];

    public required TestDatabase Database { get; init; }
    public required TestApp App { get; init; }
    public required Guid P1 { get; init; }
    public required Guid P2 { get; init; }
    public required Caller Customer { get; init; }
    public required Guid CustomerId { get; init; }
    public required Caller Admin { get; init; }
    public required Guid AdminId { get; init; }

    public static async Task<OrderScene> StartAsync(
        decimal price1 = 10.50m, decimal price2 = 3.20m, Action<TestAppOptions>? configure = null, TestDatabase? database = null)
    {
        database ??= await TestDatabase.CreateAsync();
        var app = await TestApp.StartAsync(database, configure);
        var p1 = await database.AddProductAsync("Sample product 1", price1);
        var p2 = await database.AddProductAsync("Sample product 2", price2);
        var (customer, customerId) = await app.CustomerAsync();
        var (admin, adminId) = await app.AdminAsync();
        return new OrderScene
        {
            Database = database,
            App = app,
            P1 = p1,
            P2 = p2,
            Customer = customer,
            CustomerId = customerId,
            Admin = admin,
            AdminId = adminId,
        };
    }

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        await Database.DisposeAsync();
    }

    public async Task HasOrdersAsync(long orders, long lines)
    {
        Assert.Equal(orders, await Database.CountAsync("orders"));
        Assert.Equal(lines, await Database.CountAsync("order_lines"));
    }

    /// <summary>Exactly the fields of the contract. Only an Admin sees the customer, and only a single order has lines.</summary>
    public static void HasContractFields(JsonElement order, bool asAdmin = false, bool inList = false)
    {
        List<string> expected = [.. SummaryFields];
        if (asAdmin)
        {
            expected.Insert(1, "customerId");
        }

        if (!inList)
        {
            expected.Add("lines");
            Assert.All(order.GetProperty("lines").EnumerateArray(), line => Assert.Equal(LineFields, Answer.FieldsOf(line)));
        }

        Assert.Equal(expected, Answer.FieldsOf(order));
    }

    public static (Guid, int, decimal, decimal)[] LinesOf(Answer order) =>
        [.. order.Json.GetProperty("lines").EnumerateArray().Select(line => (
            line.GetProperty("productId").GetGuid(), line.GetProperty("quantity").GetInt32(),
            line.GetProperty("unitPrice").GetDecimal(), line.GetProperty("lineTotal").GetDecimal()))];

    /// <summary>The products that a refusal names, with their prices and currency if it has them.</summary>
    public static (Guid Id, decimal? Price, string? Currency)[] ProductsOf(Answer refusal) =>
        [.. refusal.Json.GetProperty("products").EnumerateArray().Select(product => (
            product.GetProperty("productId").GetGuid(),
            product.TryGetProperty("currentPrice", out var price) ? price.GetDecimal() : (decimal?)null,
            product.TryGetProperty("currency", out var currency) ? currency.GetString() : null))];

    public static decimal TotalOf(Answer order) => order.Json.GetProperty("total").GetDecimal();

    public static string StatusOf(Answer order) => order.Json.GetProperty("status").GetString()!;

    public static DateTimeOffset TimeOf(Answer order, string field) => order.Json.GetProperty(field).GetDateTimeOffset();

    public static List<JsonElement> ItemsOf(Answer list) => [.. list.IsOk().Json.GetProperty("items").EnumerateArray()];

    public static async Task<List<Guid>> AddProductsAsync(TestDatabase database, int count, decimal price)
    {
        await database.ExecuteAsync(
            """
            INSERT INTO products (id, name, price, is_active, created_at)
            SELECT gen_random_uuid(), 'Bulk product ' || n, $2, true, now() FROM generate_series(1, $1) n
            """, count, price);
        var rows = await database.QueryAsync("SELECT id FROM products WHERE name LIKE 'Bulk product %' ORDER BY name");
        return [.. rows.Select(row => (Guid)row["id"]!)];
    }
}
