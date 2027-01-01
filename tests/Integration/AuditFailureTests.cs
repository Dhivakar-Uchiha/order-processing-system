using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

/// <summary>The table of the audit entries refuses new ones (BR-016).</summary>
public sealed class AuditFailureTests
{
    private const string Everything =
        """
        SELECT coalesce((SELECT string_agg(p::text, E'\n' ORDER BY id) FROM products p), '') || ' / '
          || coalesce((SELECT string_agg(o::text, E'\n' ORDER BY id) FROM orders o), '')
        """;

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_072_Audit_entry_fails_for_a_change()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var active = await database.AddProductAsync("Sample product 1", 10.50m);
        var inactive = await database.AddProductAsync("Sample product 2", 3.20m, isActive: false);
        var (customer, customerId) = await app.CustomerAsync();
        var (admin, _) = await app.AdminAsync();
        var toCancel = await database.AddOrderAsync(customerId, active);
        var toShip = await database.AddOrderAsync(customerId, active, "PROCESSING");
        var toDeliver = await database.AddOrderAsync(customerId, active, "SHIPPED");
        var forTheJob = await database.AddOrderAsync(customerId, active);

        Func<Task<Answer>>[] changes =
        [
            () => admin.SetPriceAsync(active, 12.00m),
            () => admin.PostAsync("/api/products", new { name = "Sample product 3", price = 1.00m }),
            () => admin.DeactivateAsync(active),
            () => admin.ReactivateAsync(inactive),
            () => customer.CancelAsync(toCancel),
            () => admin.SetStatusAsync(toShip, "SHIPPED"),
            () => admin.SetStatusAsync(toDeliver, "DELIVERED"),
        ];

        await database.RefuseAuditAsync();
        var before = await database.ScalarAsync<string>(Everything);
        var entries = await database.CountAsync("audit_entries");
        foreach (var change in changes)
        {
            (await change()).IsRefused(500, "unexpected_failure");
            Assert.Equal(before, await database.ScalarAsync<string>(Everything));
        }

        Assert.Equal(0, await app.RunJobAsync());
        Assert.Equal(before, await database.ScalarAsync<string>(Everything));
        Assert.Equal(entries, await database.CountAsync("audit_entries"));
        var failed = Assert.Single(app.Log("job_failed"));
        Assert.Equal(0, failed.GetProperty("movedOrders").GetInt32());
        Assert.Empty(app.Log("job_finished"));

        await database.AllowAuditAsync();
        foreach (var change in changes)
        {
            Assert.InRange((await change()).Status, 200, 201);
        }

        Assert.Equal(
            ["CANCELLED", "SHIPPED", "DELIVERED"],
            new[] { await database.StatusOfAsync(toCancel), await database.StatusOfAsync(toShip), await database.StatusOfAsync(toDeliver) });
        Assert.Equal(1, await database.CountAsync("products", "id = $1 AND price = 12.00 AND NOT is_active", active));
        Assert.Equal(1, await database.CountAsync("products", "id = $1 AND is_active", inactive));
        Assert.Equal(1, await database.CountAsync("products", "name = 'Sample product 3'"));

        app.Clock.AdvanceSeconds(300);
        Assert.Equal(1, await app.RunJobAsync());
        Assert.Equal("PROCESSING", await database.StatusOfAsync(forTheJob));
        Assert.Equal(entries + 8, await database.CountAsync("audit_entries"));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_073_Audit_entry_fails_for_sign_up_and_sign_in()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        await database.AddAccountAsync("sample.user");

        await database.RefuseAuditAsync();
        (await app.Visitor.SignUpAsync("other.user")).IsRefused(500, "unexpected_failure");
        for (var attempt = 0; attempt < 5; attempt++)
        {
            (await app.Visitor.TrySignInAsync("sample.user")).IsRefused(500, "unexpected_failure");
        }

        Assert.Equal(1, await database.CountAsync("accounts"));
        Assert.Equal(0, await database.CountAsync("sessions"));

        await database.AllowAuditAsync();
        (await app.Visitor.TrySignInAsync("sample.user")).IsOk();
        Assert.Equal(1, await database.CountAsync("sessions"));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_074_Audit_entry_fails_for_a_refusal()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database, options => options.Settings["RequestsPerMinute"] = "10");
        var product = await database.AddProductAsync();
        var (_, owner) = await app.CustomerAsync("first.user");
        var (customer, _) = await app.CustomerAsync("second.user");
        var order = await database.AddOrderAsync(owner, product);
        var before = await database.ScalarAsync<string>(Everything);

        await database.RefuseAuditAsync();
        var entries = await database.CountAsync("audit_entries");
        var refused = new List<Answer>
        {
            (await customer.DeactivateAsync(product)).IsRefused(403, "not_allowed"),
            (await customer.ReadOrderAsync(order)).IsRefused(404, "not_found"),
            (await customer.CancelAsync(order)).IsRefused(404, "not_found"),
        };
        for (var request = 4; request <= 10; request++)
        {
            (await customer.GetAsync("/api/products")).IsOk();
        }

        refused.Add((await customer.GetAsync("/api/products")).IsRefused(429, "too_many_requests"));
        for (var attempt = 0; attempt < 5; attempt++)
        {
            refused.Add((await app.Visitor.TrySignInAsync("first.user", "invented-pass-2")).IsRefused(401, "sign_in_failed"));
        }

        app.Clock.AdvanceSeconds(1);
        (await app.Visitor.TrySignInAsync("first.user")).IsRefused(429, "too_many_requests");

        Assert.Equal(before, await database.ScalarAsync<string>(Everything));
        Assert.Equal(entries, await database.CountAsync("audit_entries"));
        string[] kinds =
        [
            "access_refused", "access_refused", "access_refused", "request_limit_reached",
            "sign_in_refused", "sign_in_refused", "sign_in_refused", "sign_in_refused", "sign_in_refused",
        ];
        var log = app.Log("audit_entry_not_written");
        Assert.Equal(kinds, refused.Select(answer => Assert.Single(log, entry =>
            entry.GetProperty("referenceNumber").GetString() == answer.ReferenceNumber
            && entry.GetProperty("kind").GetString() != "sign_in_limit_began").GetProperty("kind").GetString()));
    }
}
