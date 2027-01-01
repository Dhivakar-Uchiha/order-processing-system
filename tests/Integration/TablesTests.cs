using Npgsql;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

/// <summary>Technical check: the database itself refuses what must never exist, whoever writes it.</summary>
public sealed class TablesTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task The_tables_refuse_what_must_never_exist()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var customer = await database.AddAccountAsync("sample.user");
        await database.AddAccountAsync("admin", "Admin");
        var product = await database.AddProductAsync("Sample product 1");
        var other = await database.AddProductAsync("Sample product 2");
        var order = await database.AddOrderAsync(customer, product);
        var second = await database.AddOrderAsync(customer, product);
        await database.ExecuteAsync("UPDATE orders SET request_key = 'key-1' WHERE id = $1", order);

        async Task RefusedAsync(string rule, string sql, params object?[] values)
        {
            var refusal = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsync(sql, values));
            Assert.Equal(rule, refusal.ConstraintName);
        }

        await RefusedAsync("ux_accounts_one_admin",
            "INSERT INTO accounts (id, user_name, user_name_key, password_hash, role, created_at) VALUES ($1, 'admin.2', 'admin.2', 'x', 'Admin', now())",
            Guid.CreateVersion7());
        await RefusedAsync("ux_orders_customer_id_request_key", "UPDATE orders SET request_key = 'key-1' WHERE id = $1", second);
        await RefusedAsync("ck_orders_total", "UPDATE orders SET total = 0.00 WHERE id = $1", order);

        const string AddLine = "INSERT INTO order_lines (order_id, product_id, position, quantity, unit_price) VALUES ($1, $2, 2, $3, 10.50)";
        await RefusedAsync("pk_order_lines", AddLine, order, product, 1);
        await RefusedAsync("ck_order_lines_quantity", AddLine, order, other, 0);
        await RefusedAsync("ck_order_lines_quantity", AddLine, order, other, 100_001);

        await RefusedAsync("ck_products_price", "UPDATE products SET price = 0.00 WHERE id = $1", product);
        await RefusedAsync("ck_system_state_one_row",
            """
            INSERT INTO system_state (id, currency_code, signing_key, session_idle_seconds, session_max_seconds, created_at)
            SELECT 2, currency_code, signing_key, session_idle_seconds, session_max_seconds, created_at FROM system_state
            """);
        await RefusedAsync("fk_order_lines_products", "DELETE FROM products WHERE id = $1", product);
        await RefusedAsync("fk_orders_accounts", "DELETE FROM accounts WHERE id = $1", customer);

        // The same writes with allowed values are possible, so each refusal above comes from its rule.
        Assert.Equal(1, await database.ExecuteAsync("UPDATE orders SET request_key = 'key-2', total = 0.01 WHERE id = $1", second));
        Assert.Equal(1, await database.ExecuteAsync(AddLine, order, other, 100_000));
        Assert.Equal(1, await database.ExecuteAsync("UPDATE products SET price = 0.01 WHERE id = $1", product));
    }
}
