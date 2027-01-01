using OrderProcessing.Start;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class AdminTests
{
    private const string FirstSecret = "first-secret";
    private const string OtherSecret = "other-secret";

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_113_First_Admin()
    {
        await using var database = await TestDatabase.CreateAsync();

        // Without the setting at all: only the real program can show this.
        await using (var program = await ProgramProcess.Start(database.ConnectionString, ("AdminPassword", null)).RunningAsync())
        {
            (await program.Visitor.GetAsync("/api/orders")).IsRefused(401, "not_signed_in");
            Assert.Equal("Warning", Assert.Single(TestApp.ReadLog(program.LogFolder, "no_admin")).GetProperty("level").GetString());
        }

        await using (var withEmpty = await StartAsync(""))
        {
            (await withEmpty.Visitor.GetAsync("/api/orders")).IsRefused(401, "not_signed_in");
            Assert.Single(withEmpty.Log("no_admin"));
        }

        Assert.Equal(0, await database.CountAsync("accounts"));

        await using (var withSecret = await StartAsync(FirstSecret))
        {
            (await withSecret.Visitor.TrySignInAsync("admin", FirstSecret)).IsOk();
            Assert.Empty(withSecret.Log("no_admin"));
        }

        var admin = Assert.Single(await database.QueryAsync("SELECT * FROM accounts"));
        Assert.Equal(("admin", "Admin"), ((string)admin["user_name"]!, (string)admin["role"]!));
        var entry = Assert.Single(await database.QueryAsync("SELECT * FROM audit_entries WHERE kind = 'admin_created'"));
        Assert.Equal(("system", (Guid)admin["id"]!), ((string)entry["actor"]!, (Guid)entry["account_id"]!));

        await using var withOther = await StartAsync(OtherSecret);
        (await withOther.Visitor.TrySignInAsync("admin", FirstSecret)).IsOk();
        (await withOther.Visitor.TrySignInAsync("admin", OtherSecret)).IsRefused(401, "sign_in_failed");
        Assert.Equal(admin["password_hash"], await database.ScalarAsync<string>("SELECT password_hash FROM accounts"));
        Assert.Equal(1, await database.CountAsync("audit_entries", "kind = 'admin_created'"));

        Task<TestApp> StartAsync(string secret) =>
            TestApp.StartAsync(database, options => options.Settings["AdminPassword"] = secret);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_114_The_name_admin()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        await database.AddAccountAsync("sample.user");
        var taken = TokenTools.WithoutReference((await app.Visitor.SignUpAsync("sample.user")).IsRefused(409, "user_name_taken"));

        await AllAreRefusedAsync();
        Assert.Equal(1, await database.CountAsync("accounts"));
        await database.AddAccountAsync("admin", "Admin");
        await AllAreRefusedAsync();
        Assert.Equal(2, await database.CountAsync("accounts"));

        async Task AllAreRefusedAsync()
        {
            foreach (var name in new[] { "admin", "Admin", "ADMIN" })
            {
                Assert.Equal(taken, TokenTools.WithoutReference((await app.Visitor.SignUpAsync(name)).IsRefused(409, "user_name_taken")));
            }
        }
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_115_Two_instances_start_with_an_empty_database()
    {
        await using var database = await TestDatabase.CreateAsync();
        Task<TestApp> first, second;
        await using (var hold = await Hold.TakeAsync(database, "SELECT pg_advisory_xact_lock($1)", SystemSetup.LockKey))
        {
            first = Task.Run(StartAsync);
            second = Task.Run(StartAsync);

            // Both bring the tables up to date first, so this takes longer than other waits. The setup waits up to 60 seconds.
            await hold.WaitForAsync(2, TimeSpan.FromSeconds(30));
            Assert.Equal(0, await database.CountAsync("system_state"));
        }

        await using var a = await first;
        await using var b = await second;
        var token = (await a.Visitor.SignInAsync("admin", FirstSecret)).Token;
        (await a.Visitor.WithToken(token).GetAsync("/api/products")).IsOk();
        (await b.Visitor.WithToken(token).GetAsync("/api/products")).IsOk();

        Assert.Equal(1, await database.CountAsync("accounts", "role = 'Admin'"));
        Assert.Equal(5, await database.CountAsync("products"));
        Assert.Equal(1, await database.CountAsync("system_state"));
        Assert.Equal(5, await database.CountAsync("audit_entries", "kind = 'product_created' AND actor = 'system'"));
        Assert.Equal(1, await database.CountAsync("audit_entries", "kind = 'admin_created' AND actor = 'system'"));
        Assert.Equal(6, await database.CountAsync("audit_entries", "actor = 'system'"));

        Task<TestApp> StartAsync() => TestApp.StartAsync(database, options =>
        {
            options.KeepSamples = true;
            options.Settings["AdminPassword"] = FirstSecret;
        });
    }
}
