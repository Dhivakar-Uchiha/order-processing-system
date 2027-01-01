using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using OrderProcessing.Platform;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

/// <summary>The description of the interface and the Swagger page exist in the environment Development and nowhere else.</summary>
public sealed class InterfaceDescriptionTests
{
    private const string Document = "/openapi/v1.json";
    private static readonly string[] Everywhere =
        ["413 request_too_large", "500 unexpected_failure", "503 database_not_available", "503 try_again"];

    private static readonly string[] SignedIn = [.. Everywhere, "401 not_signed_in", "429 too_many_requests"];

    /// <summary>The functions of the design with the role, the status of a success and the codes, written by hand.</summary>
    private static readonly Dictionary<string, (string Who, string[] Codes)> Functions = new()
    {
        ["POST /api/accounts"] = ("everybody",
            ["201", .. Everywhere, "400 invalid_input", "409 user_name_taken", "415 unsupported_media_type", "429 too_many_requests"]),
        ["POST /api/sessions"] = ("everybody",
            ["200", .. Everywhere, "400 invalid_input", "401 sign_in_failed", "415 unsupported_media_type", "429 too_many_requests"]),
        ["GET /api/products"] = ("Admin or Customer", ["200", .. SignedIn, "400 invalid_input"]),
        ["POST /api/products"] = ("Admin",
            ["201", .. SignedIn, "400 invalid_input", "403 not_allowed", "415 unsupported_media_type"]),
        ["PUT /api/products/{id}/price"] = ("Admin",
            ["200", .. SignedIn, "400 invalid_input", "403 not_allowed", "404 not_found", "415 unsupported_media_type"]),
        ["POST /api/products/{id}/deactivate"] = ("Admin", ["200", .. SignedIn, "403 not_allowed", "404 not_found"]),
        ["POST /api/products/{id}/reactivate"] = ("Admin", ["200", .. SignedIn, "403 not_allowed", "404 not_found"]),
        ["POST /api/orders"] = ("Customer",
            ["200", "201", .. SignedIn, "400 invalid_input", "400 unknown_product", "403 not_allowed", "409 price_changed",
                "409 product_not_active", "409 request_key_reused", "415 unsupported_media_type"]),
        ["GET /api/orders"] = ("Admin or Customer", ["200", .. SignedIn, "400 invalid_input"]),
        ["GET /api/orders/{id}"] = ("Admin or Customer", ["200", .. SignedIn, "404 not_found"]),
        ["POST /api/orders/{id}/cancel"] = ("Customer", ["200", .. SignedIn, "403 not_allowed", "404 not_found", "409 wrong_status"]),
        ["PUT /api/orders/{id}/status"] = ("Admin",
            ["200", .. SignedIn, "400 invalid_input", "403 not_allowed", "404 not_found", "409 wrong_status", "415 unsupported_media_type"]),
    };

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_132_a_Description_names_every_function_with_its_codes()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await StartAsync(database);
        var document = await ReadAsync(app);

        Assert.Equal(Functions.Keys.Order(StringComparer.Ordinal), FunctionsOf(document).Keys.Order(StringComparer.Ordinal));
        // A function without a description is missing on the page, so it must not exist.
        Assert.All(
            app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
                .Where(endpoint => endpoint.RoutePattern.RawText!.TrimStart('/').StartsWith("api/", StringComparison.Ordinal)),
            endpoint => Assert.NotNull(endpoint.Metadata.GetMetadata<FunctionDescription>()));
        Assert.Equal(["http", "bearer", "JWT"], new[] { "type", "scheme", "bearerFormat" }.Select(
            name => document.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer").GetProperty(name).GetString()!));
        Assert.Equal(["Accounts and sessions", "Products", "Orders"], document.GetProperty("tags").EnumerateArray().Select(group => group.GetProperty("name").GetString()!));
        foreach (var (name, function) in FunctionsOf(document))
        {
            var (who, codes) = Functions[name];
            Assert.Equal(codes.Order(StringComparer.Ordinal), CodesOf(function).Order(StringComparer.Ordinal));
            Assert.Equal(name == "POST /api/orders" ? ["201"] : [], StatusesWithLocation(function));
            Assert.Equal(who != "everybody", function.TryGetProperty("security", out var security));
            if (who == "everybody")
            {
                Assert.Equal("For everybody, without a token.", function.GetProperty("description").GetString());
            }
            else
            {
                Assert.Equal($"Role: {who}.", function.GetProperty("description").GetString());
                Assert.True(Assert.Single(security.EnumerateArray()).TryGetProperty("Bearer", out _), name);
            }
        }

        var page = await app.Http.GetAsync("/swagger/index.html");
        Assert.Equal(200, (int)page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        Assert.Contains("swagger-ui", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(200, (int)(await app.Http.GetAsync("/swagger/swagger-ui-bundle.js")).StatusCode);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_132_b_Rules_of_the_fields_follow_the_settings()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await StartAsync(database, options =>
        {
            options.Settings["MaxOrderLines"] = "3";
            options.Settings["MaxLineQuantity"] = "7";
            options.Settings["DefaultPageSize"] = "4";
            options.Settings["MaxPageSize"] = "9";
        });
        var document = await ReadAsync(app);

        Assert.Equal((1, 3), Range(Field(document, "NewOrder", "lines"), "minItems", "maxItems"));
        Assert.Equal((1, 7), Range(Field(document, "NewOrderLine", "quantity"), "minimum", "maximum"));
        Assert.Equal((0.01m, 99_999.99m), Range(Field(document, "NewOrderLine", "expectedPrice"), "minimum", "maximum"));
        Assert.Equal((0.01m, 99_999.99m), Range(Field(document, "NewProduct", "price"), "minimum", "maximum"));
        Assert.Equal((0.01m, 99_999.99m), Range(Field(document, "Price", "price"), "minimum", "maximum"));
        Assert.Equal((1, 100), Range(Field(document, "NewProduct", "name"), "minLength", "maxLength"));
        Assert.Equal((3, 50), Range(Field(document, "Credentials", "userName"), "minLength", "maxLength"));
        Assert.Equal((12, 128), Range(Field(document, "Credentials", "password"), "minLength", "maxLength"));
        // The sign-in has no such rule: it answers 401 and not 400 (see the test below).
        foreach (var field in new[] { "userName", "password" })
        {
            Assert.All(new[] { "minLength", "maxLength", "pattern" }, name => Assert.False(Field(document, "SignIn", field).TryGetProperty(name, out _)));
        }

        Assert.Equal(["SHIPPED", "DELIVERED"], Names(Field(document, "Status", "status")));
        Assert.Equal(["PENDING", "PROCESSING", "SHIPPED", "DELIVERED", "CANCELLED"], Names(Field(document, "Order", "status")));

        var functions = FunctionsOf(document);
        Assert.Equal(["page", "pageSize", "status"], Parameters(functions["GET /api/orders"]).Keys.Order());
        Assert.Equal(["page", "pageSize"], Parameters(functions["GET /api/products"]).Keys.Order());
        var size = Parameters(functions["GET /api/products"])["pageSize"].GetProperty("schema");
        Assert.Equal((1, 9), Range(size, "minimum", "maximum"));
        Assert.Equal(4, size.GetProperty("default").GetInt32());
        var key = Parameters(functions["POST /api/orders"])["Idempotency-Key"];
        Assert.Equal("header", key.GetProperty("in").GetString());
        Assert.Equal((1, 100), Range(key.GetProperty("schema"), "minLength", "maxLength"));
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_132_c_Real_answers_fit_the_description()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await StartAsync(database);
        var document = await ReadAsync(app);
        var product = await database.AddProductAsync();
        var (customer, customerId) = await app.CustomerAsync();
        var (admin, _) = await app.AdminAsync();
        var processing = await database.AddOrderAsync(customerId, product, "PROCESSING");
        var unknown = Guid.CreateVersion7();
        var seen = new HashSet<string>();

        async Task<Answer> CheckAsync(string function, Caller caller, string path, object? body, int status, string? code = null)
        {
            var answer = await caller.SendAsync(new HttpMethod(function.Split(' ')[0]), path, body);
            Assert.True(answer.Status == status && answer.Code == code, $"{function}: {answer.Status} {answer.Text}");
            Assert.Contains(code is null ? $"{status}" : $"{status} {code}", CodesOf(FunctionsOf(document)[function]));
            var content = FunctionsOf(document)[function].GetProperty("responses").GetProperty($"{status}").GetProperty("content");
            var schema = Assert.Single(content.EnumerateObject());
            Assert.Equal(schema.Name, answer.Response.Content.Headers.ContentType?.MediaType);
            CheckFits(document, schema.Value.GetProperty("schema"), answer.Json, function);
            seen.Add(function);
            return answer;
        }

        var visitor = app.Visitor;
        var credentials = new { userName = "new.user", password = "invented-pass-1" };
        await CheckAsync("POST /api/accounts", visitor, "/api/accounts", credentials, 201);
        await CheckAsync("POST /api/accounts", visitor, "/api/accounts", credentials, 409, "user_name_taken");
        await CheckAsync("POST /api/accounts", visitor, "/api/accounts", new { userName = "x" }, 400, "invalid_input");
        await CheckAsync("POST /api/sessions", visitor, "/api/sessions", credentials, 200);
        await CheckAsync("POST /api/sessions", visitor, "/api/sessions", new { userName = "new.user", password = "another-pass-1" }, 401, "sign_in_failed");

        await CheckAsync("GET /api/products", customer, "/api/products", null, 200);
        await CheckAsync("GET /api/products", customer, "/api/products?page=0", null, 400, "invalid_input");
        var created = await CheckAsync("POST /api/products", admin, "/api/products", new { name = "Sample product 2", price = 3.20m }, 201);
        await CheckAsync("POST /api/products", customer, "/api/products", new { name = "x", price = 1m }, 403, "not_allowed");
        await CheckAsync("PUT /api/products/{id}/price", admin, $"/api/products/{created.Id}/price", new { price = 4m }, 200);
        await CheckAsync("PUT /api/products/{id}/price", admin, $"/api/products/{unknown}/price", new { price = 4m }, 404, "not_found");
        await CheckAsync("POST /api/products/{id}/deactivate", admin, $"/api/products/{created.Id}/deactivate", null, 200);
        await CheckAsync("POST /api/orders", customer, "/api/orders", Caller.Order((created.Id, 1, 4m)), 409, "product_not_active");
        await CheckAsync("POST /api/products/{id}/reactivate", admin, $"/api/products/{created.Id}/reactivate", null, 200);

        var placed = await CheckAsync("POST /api/orders", customer, "/api/orders", Caller.Order((product, 2, 10.50m)), 201);
        await CheckAsync("POST /api/orders", customer, "/api/orders", Caller.Order((product, 1, 1m)), 409, "price_changed");
        await CheckAsync("POST /api/orders", customer, "/api/orders", Caller.Order((unknown, 1, 1m)), 400, "unknown_product");
        await CheckAsync("POST /api/orders", customer, "/api/orders", new StringContent("x"), 415, "unsupported_media_type");
        await CheckAsync("GET /api/orders/{id}", customer, $"/api/orders/{placed.Id}", null, 200);
        Assert.True((await CheckAsync("GET /api/orders/{id}", admin, $"/api/orders/{placed.Id}", null, 200)).Json.TryGetProperty("customerId", out _));
        await CheckAsync("GET /api/orders", admin, "/api/orders", null, 200);
        await CheckAsync("GET /api/orders", customer, "/api/orders?status=PENDING", null, 200);
        await CheckAsync("POST /api/orders/{id}/cancel", customer, $"/api/orders/{placed.Id}/cancel", null, 200);
        await CheckAsync("POST /api/orders/{id}/cancel", customer, $"/api/orders/{processing}/cancel", null, 409, "wrong_status");
        await CheckAsync("PUT /api/orders/{id}/status", admin, $"/api/orders/{processing}/status", new { status = "SHIPPED" }, 200);
        await CheckAsync("PUT /api/orders/{id}/status", admin, $"/api/orders/{processing}/status", new { status = "PENDING" }, 400, "invalid_input");
        Assert.Equal(Functions.Keys.Order(StringComparer.Ordinal), seen.Order(StringComparer.Ordinal));
    }

    /// <summary>The reason why the description names limits only for the sign-up.</summary>
    [Theory(Timeout = Limit.Normal)]
    [InlineData("x", "invented-pass-1")]
    [InlineData("sample.user", "short")]
    public async Task A_sign_in_outside_the_rules_of_the_sign_up_is_a_failed_one(string userName, string password)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database, options => options.Settings["SignInFailuresPerUserName"] = "2");
        (await app.Visitor.SignUpAsync(userName, password)).IsRefused(400, "invalid_input");
        (await app.Visitor.TrySignInAsync(userName, password)).IsRefused(401, "sign_in_failed");
        (await app.Visitor.TrySignInAsync(userName, password)).IsRefused(401, "sign_in_failed");
        (await app.Visitor.TrySignInAsync(userName, password)).IsRefused(429, "too_many_requests");
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_132_d_Development_opens_nothing_else()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await StartAsync(database);
        var (customer, _) = await app.CustomerAsync();
        foreach (var (name, (who, _)) in Functions)
        {
            var method = new HttpMethod(name.Split(' ')[0]);
            var path = name.Split(' ')[1].Replace("{id}", $"{Guid.CreateVersion7()}", StringComparison.Ordinal);
            if (who != "everybody")
            {
                (await app.Visitor.SendAsync(method, path, new { })).IsRefused(401, "not_signed_in");
            }

            if (who == "Admin")
            {
                (await customer.SendAsync(method, path, new { })).IsRefused(403, "not_allowed");
            }
        }

        // A wrong kind of body is not looked at before the sign-in, as in every other environment.
        (await app.Visitor.SendAsync(HttpMethod.Post, "/api/orders", new StringContent("x"))).IsRefused(401, "not_signed_in");
        (await app.Visitor.GetAsync("/x")).IsRefused(401, "not_signed_in");
        (await customer.GetAsync("/x")).IsRefused(404, "not_found");
    }

    [Theory(Timeout = Limit.Normal)]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Develop")]
    public async Task TC_133_a_No_description_outside_Development(string environment)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database, options => options.Environment = environment);
        await CheckAbsentAsync(app.Visitor, (await app.CustomerAsync()).Caller);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_133_b_No_description_if_no_environment_is_named()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var program = await ProgramProcess
            .Start(database.ConnectionString, ("ASPNETCORE_ENVIRONMENT", null), ("DOTNET_ENVIRONMENT", null)).RunningAsync();
        (await program.Visitor.SignUpAsync("sample.user")).IsCreated();
        await CheckAbsentAsync(program.Visitor, await program.Visitor.SignInAsync("sample.user"));
    }

    private static async Task CheckAbsentAsync(Caller visitor, Caller customer)
    {
        foreach (var address in new[] { Document, "/openapi", "/swagger", "/swagger/", "/swagger/index.html", "/swagger/index.js", "/swagger/swagger-ui-bundle.js" })
        {
            (await visitor.GetAsync(address)).IsRefused(401, "not_signed_in");
            (await customer.GetAsync(address)).IsRefused(404, "not_found");
        }
    }

    private static Task<TestApp> StartAsync(TestDatabase database, Action<TestAppOptions>? configure = null) =>
        TestApp.StartAsync(database, options =>
        {
            options.Environment = "Development";
            configure?.Invoke(options);
        });

    private static async Task<JsonElement> ReadAsync(TestApp app) => (await app.Visitor.GetAsync(Document)).IsOk().Json;

    private static Dictionary<string, JsonElement> FunctionsOf(JsonElement document) => document.GetProperty("paths").EnumerateObject()
        .SelectMany(path => path.Value.EnumerateObject().Select(method => (Name: $"{method.Name.ToUpperInvariant()} {path.Name}", method.Value)))
        .ToDictionary(function => function.Name, function => function.Value);

    /// <summary>A success as its status, a refusal as status and code.</summary>
    private static List<string> CodesOf(JsonElement function) =>
    [
        .. function.GetProperty("responses").EnumerateObject().SelectMany(answer =>
            answer.Value.GetProperty("content").EnumerateObject().Single().Value.TryGetProperty("examples", out var examples)
                ? examples.EnumerateObject().Select(example => $"{answer.Name} {example.Name}")
                : [answer.Name]),
    ];

    private static IEnumerable<string> StatusesWithLocation(JsonElement function) => function.GetProperty("responses").EnumerateObject()
        .Where(answer => answer.Value.GetProperty("headers").TryGetProperty("Location", out _)).Select(answer => answer.Name);

    private static Dictionary<string, JsonElement> Parameters(JsonElement function) =>
        function.GetProperty("parameters").EnumerateArray().ToDictionary(parameter => parameter.GetProperty("name").GetString()!);

    private static JsonElement Field(JsonElement document, string schema, string field) =>
        document.GetProperty("components").GetProperty("schemas").GetProperty(schema).GetProperty("properties").GetProperty(field);

    private static (decimal, decimal) Range(JsonElement schema, string lowest, string highest) =>
        (schema.GetProperty(lowest).GetDecimal(), schema.GetProperty(highest).GetDecimal());

    private static string[] Names(JsonElement schema) => [.. schema.GetProperty("enum").EnumerateArray().Select(name => name.GetString()!)];

    /// <summary>The kind of each value, no unknown field, and none missing that the description promises.</summary>
    private static void CheckFits(JsonElement document, JsonElement schema, JsonElement value, string place)
    {
        if (schema.TryGetProperty("$ref", out var reference))
        {
            schema = document.GetProperty("components").GetProperty("schemas").GetProperty(reference.GetString()!.Split('/')[^1]);
        }

        var kind = schema.GetProperty("type").GetString();
        Assert.True(kind == value.ValueKind switch
        {
            JsonValueKind.Object => "object",
            JsonValueKind.Array => "array",
            JsonValueKind.String => "string",
            JsonValueKind.True or JsonValueKind.False => "boolean",
            JsonValueKind.Number when kind == "integer" && value.TryGetInt64(out _) => "integer",
            JsonValueKind.Number => "number",
            _ => "nothing",
        }, $"{place} is not {kind}: {value}");
        if (kind == "string" && schema.TryGetProperty("enum", out _))
        {
            Assert.Contains(value.GetString(), Names(schema));
        }

        foreach (var item in kind == "array" ? value.EnumerateArray() : Enumerable.Empty<JsonElement>())
        {
            CheckFits(document, schema.GetProperty("items"), item, $"{place}[]");
        }

        if (kind == "object")
        {
            foreach (var name in schema.GetProperty("required").EnumerateArray())
            {
                Assert.True(value.TryGetProperty(name.GetString()!, out _), $"{place}: {name} is missing in {value}");
            }

            foreach (var field in value.EnumerateObject())
            {
                Assert.True(schema.GetProperty("properties").TryGetProperty(field.Name, out var rule), $"{place}: {field.Name} is not described");
                CheckFits(document, rule, field.Value, $"{place}.{field.Name}");
            }
        }
    }
}
