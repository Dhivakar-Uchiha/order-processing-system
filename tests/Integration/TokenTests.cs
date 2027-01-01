using System.Buffers.Text;
using System.Security.Cryptography;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class TokenTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_088_Every_function_without_a_valid_token()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync();
        var (customer, customerId) = await app.CustomerAsync();
        var (admin, _) = await app.AdminAsync();
        var otherId = await database.AddAccountAsync("other.user");
        var pending = await database.AddOrderAsync(customerId, product);
        var processing = await database.AddOrderAsync(customerId, product, "PROCESSING");

        // Each function is called by somebody who may use it, so only the token can be the reason for a refusal.
        (Caller Caller, HttpMethod Method, string Path, object? Body)[] functions =
        [
            (customer, HttpMethod.Get, "/api/products", null),
            (admin, HttpMethod.Post, "/api/products", new { name = "Sample product 2", price = 3.20m }),
            (admin, HttpMethod.Put, $"/api/products/{product}/price", new { price = 12.00m }),
            (admin, HttpMethod.Post, $"/api/products/{product}/deactivate", null),
            (admin, HttpMethod.Post, $"/api/products/{product}/reactivate", null),
            (customer, HttpMethod.Post, "/api/orders", Caller.Order((product, 1, 10.50m))),
            (customer, HttpMethod.Get, $"/api/orders/{pending}", null),
            (customer, HttpMethod.Get, "/api/orders", null),
            (customer, HttpMethod.Post, $"/api/orders/{pending}/cancel", null),
            (admin, HttpMethod.Put, $"/api/orders/{processing}/status", new { status = "SHIPPED" }),
            (customer, HttpMethod.Get, "/x", null),
        ];
        var key = TokenTools.KeyOf(app);
        var anHourAgo = new DateTimeOffset(app.Clock.UtcNow.AddHours(-1)).ToUnixTimeSeconds();
        (string Name, Func<string, string?> Forge)[] forgeries =
        [
            ("no token", _ => null),
            ("text", _ => "sample-text"),
            ("first letter of the signature", TokenTools.WithOtherFirstLetterOfSignature),
            ("another key", TokenTools.SignedWithAnotherKey),
            ("algorithm none", TokenTools.WithoutAlgorithm),
            ("algorithm HS384", token => TokenTools.SignedWithHs384(token, key)),
            ("second name of HS256", token => TokenTools.WithSecondNameOfAlgorithm(token, key)),
            ("other issuer", token => TokenTools.Changed(token, key, payload => payload["iss"] = "other")),
            ("other audience", token => TokenTools.Changed(token, key, payload => payload["aud"] = "other")),
            ("end 1 hour ago", token => TokenTools.Changed(token, key, payload => payload["exp"] = anHourAgo)),
            ("unknown session number", token => TokenTools.Changed(token, key,
                payload => payload["sid"] = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)))),
            ("open session of another account", token => TokenTools.Changed(token, key, payload => payload["sub"] = $"{otherId}")),
        ];

        // The way in which the forged tokens are made is right: without a change the result is accepted.
        (await customer.WithToken(TokenTools.Changed(customer.Token!, key, _ => { })).GetAsync("/api/orders")).IsOk();
        (await customer.GetAsync("/api/orders")).IsOk();
        (await admin.GetAsync("/api/orders")).IsOk();
        var before = await StateAsync(database);

        string? text = null;
        foreach (var (caller, method, path, body) in functions)
        {
            foreach (var (name, forge) in forgeries)
            {
                var answer = await caller.WithToken(forge(caller.Token!)).SendAsync(method, path, body);

                Assert.True(answer.Status == 401 && answer.Code == "not_signed_in", $"{method} {path} with {name}: {answer.Status} {answer.Text}");
                text ??= TokenTools.WithoutReference(answer);
                Assert.Equal(text, TokenTools.WithoutReference(answer));
                Assert.Equal("Bearer", answer.Response.Headers.WwwAuthenticate.ToString());
            }
        }

        Assert.Equal(before, await StateAsync(database));
        (await customer.GetAsync("/api/orders")).IsOk();
        (await admin.GetAsync("/api/orders")).IsOk();
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_089_The_signing_key_is_replaced()
    {
        await using var database = await TestDatabase.CreateAsync();
        Caller old;
        Guid order;
        string orderText;
        await using (var app = await TestApp.StartAsync(database))
        {
            var product = await database.AddProductAsync();
            (old, _) = await app.CustomerAsync();
            var placed = (await old.OrderAsync(null, (product, 2, 10.50m))).IsCreated();
            (order, orderText) = (placed.Id, placed.Text);
            await app.StopAsync();
        }

        Assert.Equal(1, await database.ExecuteAsync("UPDATE system_state SET signing_key = $1", RandomNumberGenerator.GetBytes(32)));

        await using var again = await TestApp.StartAsync(database);
        (await again.Visitor.WithToken(old.Token).ReadOrderAsync(order)).IsRefused(401, "not_signed_in");
        var customer = await again.Visitor.SignInAsync("sample.user");
        Assert.Equal(orderText, (await customer.ReadOrderAsync(order)).IsOk().Text);
        Assert.Equal("INR", await database.ScalarAsync<string>("SELECT currency_code FROM system_state"));
        Assert.Equal(1, await database.CountAsync("orders"));

        // A further start keeps the new key.
        await again.StopAsync();
        await using var third = await TestApp.StartAsync(database);
        (await third.Visitor.WithToken(customer.Token).ReadOrderAsync(order)).IsOk();
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_123_The_role_never_comes_from_the_caller()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var product = await database.AddProductAsync();
        var (customer, _) = await app.CustomerAsync();

        (await customer.PostAsync("/api/orders",
            new { role = "Admin", lines = new[] { new { productId = product, quantity = 1, expectedPrice = 10.50m } } })).IsInvalid("role");
        (await app.Visitor.PostAsync("/api/accounts",
            new { userName = "other.user", password = TestData.Password, role = "Admin" })).IsInvalid("role");
        (await customer.PostAsync("/api/products", new { name = "Sample product 2", price = 3.20m }, ("X-Role", "Admin")))
            .IsRefused(403, "not_allowed");

        var forged = TokenTools.ChangedWithoutKey(customer.Token!, payload => payload["role"] = "Admin");
        (await customer.WithToken(forged).SetPriceAsync(product, 12.00m)).IsRefused(401, "not_signed_in");

        var signed = customer.WithToken(TokenTools.Changed(customer.Token!, TokenTools.KeyOf(app), payload => payload["role"] = "Admin"));
        (await signed.GetAsync("/api/orders")).IsOk();
        (await signed.SetPriceAsync(product, 12.00m)).IsRefused(403, "not_allowed");

        var account = Assert.Single(await database.QueryAsync("SELECT user_name, role FROM accounts"));
        Assert.Equal(("sample.user", "Customer"), ((string)account["user_name"]!, (string)account["role"]!));
        Assert.Equal(0, await database.CountAsync("orders"));
        Assert.Equal(10.50m, await database.ScalarAsync<decimal>("SELECT price FROM products"));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_125_Old_token_at_the_sign_in()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database);
        var (customer, _) = await app.CustomerAsync();
        app.Clock.AdvanceSeconds(301);

        (await customer.GetAsync("/api/orders")).IsRefused(401, "not_signed_in");
        (await customer.TrySignInAsync("sample.user")).IsOk();
        (await customer.SignUpAsync("other.user")).IsCreated();
    }

    /// <summary>Everything that one of the functions could change.</summary>
    private static async Task<string> StateAsync(TestDatabase database) => string.Join('\n',
        await database.ScalarAsync<string>("SELECT string_agg(o::text, ';' ORDER BY id) FROM orders o"),
        await database.ScalarAsync<string>("SELECT string_agg(p::text, ';' ORDER BY id) FROM products p"),
        await database.CountAsync("audit_entries"),
        await database.ScalarAsync<string>("SELECT string_agg(s::text, ';' ORDER BY number_hash) FROM sessions s"));
}
