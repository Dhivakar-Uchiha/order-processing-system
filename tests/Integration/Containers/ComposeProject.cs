using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration.Containers;

/// <summary>
/// The delivered compose.yaml as a project of its own: own name, ports, volumes and invented values. At the end only what
/// belongs to this project is removed.
/// </summary>
public sealed class ComposeProject : IAsyncDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("order-processing-compose-").FullName;
    private readonly string _settingsFile;

    public ComposeProject(bool withPassword = true)
    {
        _settingsFile = Path.Combine(_folder, "values.env");
        Port = FreePort();
        TestDatabasePort = FreePort();
        Settings["APP_PORT"] = $"{Port}";
        Settings["TEST_DB_PORT"] = $"{TestDatabasePort}";
        Settings["CurrencyCode"] = "INR";
        Settings["AdminPassword"] = AdminPassword;
        if (withPassword)
        {
            Settings["DB_PASSWORD"] = DatabasePassword;
        }

        Http.BaseAddress = new Uri($"http://127.0.0.1:{Port}");
    }

    public string Name { get; } = $"order-test-{Guid.NewGuid():N}"[..23];
    public int Port { get; }
    public int TestDatabasePort { get; }
    public string AdminPassword { get; } = $"invented-{Guid.NewGuid():N}";
    public string DatabasePassword { get; } = $"invented{Guid.NewGuid():N}";
    public Dictionary<string, string> Settings { get; } = new();
    public HttpClient Http { get; } = new();
    public Caller Visitor => new(Http);

    public async Task<CommandResult> RunAsync(params string[] arguments)
    {
        await File.WriteAllLinesAsync(_settingsFile, Settings.Select(setting => $"{setting.Key}={setting.Value}"));
        return await Command.RunAsync(
            "docker",
            ["compose", "--project-name", Name, "--file", Path.Combine(Command.Root, "compose.yaml"), "--env-file", _settingsFile, .. arguments]);
    }

    /// <summary>Starts application and database, and waits until the application answers.</summary>
    public async Task UpAsync()
    {
        (await RunAsync("up", "--detach", "--build")).IsOk();
        await TestApp.UntilAsync(AnswersAsync, "the application in the container answers", 60);
    }

    public async Task<JsonElement> InspectAsync(string service)
    {
        var id = (await RunAsync("ps", "--all", "--quiet", service)).IsOk().Output.Trim();
        Assert.NotEmpty(id);
        var text = (await Command.RunAsync("docker", ["inspect", id])).IsOk().Output;
        return JsonDocument.Parse(text).RootElement[0].Clone();
    }

    /// <summary>The files of the log, read from the volume itself and not through the application.</summary>
    public async Task<(string[] Names, JsonElement[] Entries, string Text)> ReadLogVolumeAsync()
    {
        string[] inVolume = ["run", "--rm", "--network", "none", "--volume", $"{Name}_logs:/volume:ro", "--entrypoint", "sh", "postgres:18.7", "-c"];
        var names = (await Command.RunAsync("docker", [.. inVolume, "ls /volume"])).IsOk().Output;
        var text = (await Command.RunAsync("docker", [.. inVolume, "cat /volume/*"])).IsOk().Output;
        var complete = text[..(text.LastIndexOf('\n') + 1)];
        return (
            names.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            [.. complete.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonDocument.Parse(line).RootElement.Clone())],
            text);
    }

    /// <summary>Runs SQL over the network of the project, as another container would.</summary>
    public Task<CommandResult> QueryAsync(string user, string database, string sql) => Command.RunAsync(
        "docker",
        [
            "run", "--rm", "--network", $"{Name}_internal", "--env", "PGPASSWORD", "postgres:18.7",
            "psql", "--no-psqlrc", "--tuples-only", "--no-align", "--host", "db", "--username", user, "--dbname", database, "--command", sql,
        ],
        new Dictionary<string, string> { ["PGPASSWORD"] = DatabasePassword });

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        Settings["DB_PASSWORD"] = DatabasePassword;
        var removed = await RunAsync("--profile", "tests", "down", "--volumes", "--rmi", "local", "--timeout", "5");
        Directory.Delete(_folder, recursive: true);
        removed.IsOk();
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task<bool> AnswersAsync()
    {
        try
        {
            using var response = await Http.GetAsync("/api/products");
            return response.StatusCode == HttpStatusCode.Unauthorized;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }
}

/// <summary>The cases with containers run one after the other, and with no other case.</summary>
[CollectionDefinition(nameof(Containers), DisableParallelization = true)]
public sealed class Containers;
