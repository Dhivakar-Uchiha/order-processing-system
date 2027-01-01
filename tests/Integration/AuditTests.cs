using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class AuditTests
{
    private static readonly DateTime TenOClock = new(2027, 1, 4, 10, 0, 0, DateTimeKind.Utc);

    /// <summary>All columns except the running number, so nothing can stand in an entry that the test does not expect.</summary>
    private sealed record Entry(
        DateTime At, string Kind, string Actor, string? ReferenceNumber, Guid? Account, Guid? Order = null, Guid? Product = null,
        string? OldStatus = null, string? NewStatus = null, decimal? OldPrice = null, decimal? NewPrice = null);

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_099_Audit_entries_of_successful_actions()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync("Sample product 1", 10.50m);
        var (customer, customerId) = await app.CustomerAsync();
        var (admin, adminId) = await app.AdminAsync();
        var toShip = await database.AddOrderAsync(customerId, product, "PROCESSING");
        var toCancel = await database.AddOrderAsync(customerId, product);
        await database.ExecuteAsync("DELETE FROM audit_entries");

        var seconds = 0;
        var expected = new List<Entry>();
        async Task<Answer> DoAsync(Func<Task<Answer>> action)
        {
            app.Clock.AdvanceSeconds(1);
            seconds++;
            var answer = await action();
            Assert.InRange(answer.Status, 200, 201);
            return answer;
        }

        DateTime Now() => TenOClock.AddSeconds(seconds);

        var answer = await DoAsync(() => admin.SetStatusAsync(toShip, "SHIPPED"));
        expected.Add(new(Now(), "order_status_changed", "account", answer.ReferenceNumber, adminId, toShip, OldStatus: "PROCESSING", NewStatus: "SHIPPED"));
        answer = await DoAsync(() => admin.SetStatusAsync(toShip, "DELIVERED"));
        expected.Add(new(Now(), "order_status_changed", "account", answer.ReferenceNumber, adminId, toShip, OldStatus: "SHIPPED", NewStatus: "DELIVERED"));
        answer = await DoAsync(() => customer.CancelAsync(toCancel));
        expected.Add(new(Now(), "order_status_changed", "account", answer.ReferenceNumber, customerId, toCancel, OldStatus: "PENDING", NewStatus: "CANCELLED"));
        answer = await DoAsync(() => admin.SetPriceAsync(product, 12.00m));
        expected.Add(new(Now(), "product_price_changed", "account", answer.ReferenceNumber, adminId, Product: product, OldPrice: 10.50m, NewPrice: 12.00m));
        answer = await DoAsync(() => admin.PostAsync("/api/products", new { name = "Sample product 2", price = 3.20m }));
        expected.Add(new(Now(), "product_created", "account", answer.ReferenceNumber, adminId, Product: answer.Id, NewPrice: 3.20m));
        answer = await DoAsync(() => admin.DeactivateAsync(product));
        expected.Add(new(Now(), "product_deactivated", "account", answer.ReferenceNumber, adminId, Product: product));
        answer = await DoAsync(() => admin.ReactivateAsync(product));
        expected.Add(new(Now(), "product_reactivated", "account", answer.ReferenceNumber, adminId, Product: product));
        answer = await DoAsync(() => app.Visitor.SignUpAsync("other.user"));
        var otherId = answer.Id;
        expected.Add(new(Now(), "signed_up", "account", answer.ReferenceNumber, otherId));
        answer = await DoAsync(() => app.Visitor.TrySignInAsync("other.user"));
        expected.Add(new(Now(), "signed_in", "account", answer.ReferenceNumber, otherId));

        Assert.Equal(expected, await EntriesAsync(database));

        // Three orders in one run: one entry each, all with the number of the run.
        var due = new List<Guid>();
        for (var minute = 1; minute <= 3; minute++)
        {
            due.Add(await database.AddOrderAsync(customerId, product, createdAt: TenOClock.AddMinutes(-minute)));
        }

        Assert.Equal(3, await app.RunJobAsync());
        var run = Assert.Single(app.Log("job_finished")).GetProperty("referenceNumber").GetString();
        var ofTheJob = (await EntriesAsync(database)).Skip(expected.Count).ToList();
        Assert.Equal(
            due.Order().Select(order => new Entry(Now(), "order_status_changed", "job", run, null, order, OldStatus: "PENDING", NewStatus: "PROCESSING")),
            ofTheJob.OrderBy(entry => entry.Order));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_100_Audit_entry_of_a_refused_sign_in()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var known = await database.AddAccountAsync("known.mark");

        var first = (await app.Visitor.TrySignInAsync("known.mark", "password-mark-1")).IsRefused(401, "sign_in_failed");
        var second = (await app.Visitor.TrySignInAsync("unknown.mark", "password-mark-2")).IsRefused(401, "sign_in_failed");

        Assert.Equal(
            [
                new(TenOClock, "sign_in_refused", "account", first.ReferenceNumber, known),
                new Entry(TenOClock, "sign_in_refused", "unknown", second.ReferenceNumber, null),
            ],
            await EntriesAsync(database));
        Assert.Equal(0, await database.CountAsync("audit_entries a", "a::text ILIKE '%mark%'"));
    }

    private static async Task<List<Entry>> EntriesAsync(TestDatabase database) =>
    [
        .. (await database.AuditAsync()).Select(row =>
        {
            Assert.Equal(12, row.Count);
            return new Entry(
                (DateTime)row["at"]!, (string)row["kind"]!, (string)row["actor"]!, (string?)row["reference_number"], (Guid?)row["account_id"],
                (Guid?)row["order_id"], (Guid?)row["product_id"], (string?)row["old_status"], (string?)row["new_status"],
                (decimal?)row["old_price"], (decimal?)row["new_price"]);
        }),
    ];
}
