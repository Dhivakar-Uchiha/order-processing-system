using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration.Containers;

[Collection(nameof(Containers))]
[Trait("Category", "Container")]
public sealed partial class ContainerTests
{
    private const int LargestBody = 262_144;

    [Fact(Timeout = Limit.Containers)]
    public async Task TC_081_The_containers_work_together()
    {
        await using var compose = new ComposeProject();
        await compose.UpAsync();

        var app = await compose.InspectAsync("app");
        Assert.Equal("app", app.GetProperty("Config").GetProperty("User").GetString());
        Assert.Equal(0, app.GetProperty("RestartCount").GetInt32());
        Assert.NotEqual("root", await UserOfProcessAsync(app));
        await CheckFileSystemAsync(app);

        (await compose.Visitor.SignUpAsync("sample.user")).IsCreated();
        var customer = await compose.Visitor.SignInAsync("sample.user");
        var product = (await customer.GetAsync("/api/products")).IsOk().Json.GetProperty("items")[0];
        var line = (product.GetProperty("id").GetGuid(), 1, product.GetProperty("price").GetDecimal());
        var first = (await customer.OrderAsync(null, line)).IsCreated().Id;
        var body = await Caller.ContentOf(Caller.Order(line))!.ReadAsStringAsync();
        var largest = body + new string(' ', LargestBody - Encoding.UTF8.GetByteCount(body));
        var second = (await customer.PostAsync("/api/orders", largest)).IsCreated().Id;

        var (names, entries, text) = await compose.ReadLogVolumeAsync();
        Assert.Matches(LogFileName(), Assert.Single(names));
        Assert.Equal((300, 0), StartedWith(entries, 0));
        Assert.DoesNotContain(compose.AdminPassword, text, StringComparison.Ordinal);
        Assert.DoesNotContain(compose.DatabasePassword, text, StringComparison.Ordinal);

        await CheckPortsAsync(compose);
        await CheckDatabaseAccountsAsync(compose);

        // TC-133 c): the delivered container has no description of the interface, and gets it only by the setting.
        (await customer.GetAsync("/swagger/index.html")).IsRefused(404, "not_found");
        (await compose.Visitor.GetAsync("/openapi/v1.json")).IsRefused(401, "not_signed_in");

        // The second start, with the same volumes and another interval.
        (await compose.RunAsync("down")).IsOk();
        compose.Settings["JobIntervalSeconds"] = "5";
        compose.Settings["ASPNETCORE_ENVIRONMENT"] = "Development";
        await compose.UpAsync();
        Assert.Equal(200, (int)(await compose.Http.GetAsync("/swagger/index.html")).StatusCode);
        (await compose.Visitor.GetAsync("/openapi/v1.json")).IsOk();
        customer = await compose.Visitor.SignInAsync("sample.user");
        await TestApp.UntilAsync(
            async () => await StatusAsync(customer, first) == "PROCESSING" && await StatusAsync(customer, second) == "PROCESSING",
            "the job has moved both orders", 15);

        (_, entries, _) = await compose.ReadLogVolumeAsync();
        Assert.Equal((5, 0), StartedWith(entries, 1));
        Assert.Contains(entries, entry => EventOf(entry) == "job_finished" && entry.GetProperty("movedOrders").GetInt32() == 2);

        (await compose.RunAsync("--profile", "tests", "up", "--detach", "--wait", "test-db")).IsOk();
        Assert.Equal([$"127.0.0.1:{compose.TestDatabasePort}"], PortsOf(await compose.InspectAsync("test-db")));
    }

    [Theory(Timeout = Limit.Containers)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TC_081_Without_the_password_of_the_database(bool isEmpty)
    {
        await using var compose = new ComposeProject(withPassword: false);
        if (isEmpty)
        {
            compose.Settings["DB_PASSWORD"] = "";
        }

        var result = await compose.RunAsync("up", "--detach");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("DB_PASSWORD", result.Errors, StringComparison.Ordinal);
        var containers = await Command.RunAsync(
            "docker", ["ps", "--all", "--quiet", "--filter", $"label=com.docker.compose.project={compose.Name}"]);
        Assert.Empty(containers.IsOk().Output.Trim());
    }

    [Fact(Timeout = Limit.Containers)]
    public async Task TC_126_Nothing_sensitive_in_the_log_of_the_database()
    {
        const string TakenName = "taken.name.4711";
        const string RefusedName = "refused.name.4712";
        const string Hash = "invented-hash-4713";
        await using var compose = new ComposeProject();
        await compose.UpAsync();

        (await compose.Visitor.SignUpAsync(TakenName)).IsCreated();
        Assert.Equal(409, (await compose.Visitor.SignUpAsync(TakenName)).Status);
        var refused = await compose.QueryAsync(
            "order_app", "order_processing",
            $"""
             INSERT INTO accounts (id, user_name, user_name_key, password_hash, role, created_at)
             VALUES (gen_random_uuid(), '{RefusedName}', '{RefusedName}', '{Hash}', 'Unknown', now())
             """);
        // The caller sees the values, so the row was really refused because of them.
        Assert.Contains(Hash, refused.Errors, StringComparison.Ordinal);

        var log = (await compose.RunAsync("logs", "--no-color", "db")).IsOk().All;
        Assert.Contains("duplicate key value violates unique constraint", log, StringComparison.Ordinal);
        Assert.Contains("violates check constraint", log, StringComparison.Ordinal);
        Assert.DoesNotContain(TakenName, log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(RefusedName, log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Hash, log, StringComparison.Ordinal);
        Assert.DoesNotContain("argon2", log, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task CheckFileSystemAsync(JsonElement app)
    {
        var host = app.GetProperty("HostConfig");
        Assert.True(host.GetProperty("ReadonlyRootfs").GetBoolean());
        Assert.Equal("ALL", Assert.Single(host.GetProperty("CapDrop").EnumerateArray()).GetString());
        Assert.Contains("no-new-privileges:true", host.GetProperty("SecurityOpt").EnumerateArray().Select(option => option.GetString()));

        // The image has no shell, so the program itself tries to write: once more, without a database, with its log in a folder
        // where every account may write if the file system allows it.
        var second = await Command.RunAsync(
            "docker",
            [
                "exec", "--env", "LogFolder=/tmp/log", "--env", "ConnectionStrings__Database=Host=127.0.0.1;Port=1;Database=invented;Username=invented",
                app.GetProperty("Id").GetString()!, "dotnet", "OrderProcessing.dll",
            ]);
        Assert.Equal(1, second.ExitCode);
        Assert.Contains("The system log cannot be written", second.All, StringComparison.Ordinal);
    }

    private static async Task CheckPortsAsync(ComposeProject compose)
    {
        Assert.Equal([$"127.0.0.1:{compose.Port}"], PortsOf(await compose.InspectAsync("app")));
        Assert.Empty(PortsOf(await compose.InspectAsync("db")));
        var services = (await compose.RunAsync("ps", "--all", "--services")).IsOk().Output;
        Assert.Equal(["app", "db"], services.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Order());
    }

    private static async Task CheckDatabaseAccountsAsync(ComposeProject compose)
    {
        var rights = await compose.QueryAsync(
            "order_app", "order_processing",
            "SELECT rolsuper, rolcreatedb, rolcreaterole, rolreplication, rolbypassrls FROM pg_roles WHERE rolname = current_user");
        Assert.Equal("f|f|f|f|f", rights.IsOk().Output.Trim());
        var owned = await compose.QueryAsync(
            "order_app", "order_processing", "SELECT datname FROM pg_database WHERE pg_get_userbyid(datdba) = 'order_app'");
        Assert.Equal("order_processing", owned.IsOk().Output.Trim());

        var administrator = await compose.QueryAsync("postgres", "postgres", "SELECT 1");
        Assert.NotEqual(0, administrator.ExitCode);
        Assert.Contains("password authentication failed for user \"postgres\"", administrator.Errors, StringComparison.Ordinal);
    }

    private static async Task<string> UserOfProcessAsync(JsonElement container)
    {
        var processes = await Command.RunAsync("docker", ["top", container.GetProperty("Id").GetString()!, "-eo", "user,pid,comm"]);
        var lines = processes.IsOk().Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return Assert.Single(lines.Skip(1)).Split(' ')[0];
    }

    private static string[] PortsOf(JsonElement container) =>
    [
        .. container.GetProperty("NetworkSettings").GetProperty("Ports").EnumerateObject()
            .Where(port => port.Value.ValueKind == JsonValueKind.Array)
            .SelectMany(port => port.Value.EnumerateArray())
            .Select(binding => $"{binding.GetProperty("HostIp").GetString()}:{binding.GetProperty("HostPort").GetString()}"),
    ];

    private static string? EventOf(JsonElement entry) => entry.GetProperty("event").GetString();

    private static (int Interval, int Age) StartedWith(JsonElement[] entries, int start)
    {
        var started = entries.Where(entry => EventOf(entry) == "system_started").ToArray();
        Assert.Equal(start + 1, started.Length);
        var settings = started[start].GetProperty("settings");
        return (settings.GetProperty("JobIntervalSeconds").GetInt32(), settings.GetProperty("MinimumOrderAgeSeconds").GetInt32());
    }

    private static async Task<string?> StatusAsync(Caller customer, Guid order) =>
        (await customer.ReadOrderAsync(order)).IsOk().Json.GetProperty("status").GetString();

    [GeneratedRegex(@"^system-\d{10}\.log$")]
    private static partial Regex LogFileName();
}
