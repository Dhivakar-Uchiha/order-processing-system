using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;
using OrderProcessing.Orders.Job;
using OrderProcessing.Platform.Database;

namespace OrderProcessing.Tests.Integration.Support;

/// <summary>Sets the address of the connection from a header of the test. Runs before everything of the application.</summary>
public sealed class SourceFilter : IStartupFilter
{
    public const string Header = "X-Test-Source";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, following) =>
        {
            if (context.Request.Headers.TryGetValue(Header, out var source))
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(source.ToString());
                context.Request.Headers.Remove(Header);
            }

            return following(context);
        });
        next(app);
    };
}

/// <summary>What a test wants to be different.</summary>
public sealed class TestAppOptions
{
    /// <summary>Settings by their name. All others have their default, whatever the computer has set.</summary>
    public Dictionary<string, string> Settings { get; } = new();

    public TestClock Clock { get; set; } = new();

    public string Environment { get; set; } = "Production";

    /// <summary>Off, because the first run of the timer would move orders in the middle of other cases.</summary>
    public bool WithJobTimer { get; set; }

    /// <summary>The five products of the first start are deleted right after it.</summary>
    public bool KeepSamples { get; set; }

    public string? ConnectionString { get; set; }

    public Action<IServiceCollection>? Services { get; set; }
}

/// <summary>The real application on a real port with a real database. Only the clock is moved by the test.</summary>
public sealed class TestApp : IAsyncDisposable
{
    private static readonly string[] SettingNames =
    [
        "JobIntervalSeconds", "MinimumOrderAgeSeconds", "MaxOrderLines", "MaxLineQuantity", "DefaultPageSize", "MaxPageSize",
        "SessionIdleSeconds", "SessionMaxSeconds", "RequestsPerMinute", "SignInFailuresPerUserName", "SignInFailuresPerSource",
        "SignInsPerUserName", "SignUpsPerSource", "LogRetentionDays", "AdminPassword",
    ];

    private readonly Factory _factory;
    private bool _isStopped;

    private TestApp(TestDatabase database, TestAppOptions options, Factory factory, string logFolder)
    {
        Database = database;
        Clock = options.Clock;
        LogFolder = logFolder;
        _factory = factory;
        Http = factory.CreateClient();
        Visitor = new Caller(Http);
    }

    public TestDatabase Database { get; }
    public TestClock Clock { get; }
    public Faults Faults => _factory.Faults;
    public string LogFolder { get; }
    public HttpClient Http { get; }
    public Uri Address => Http.BaseAddress!;
    public Caller Visitor { get; }
    public IServiceProvider Services => _factory.Services;
    public PendingOrdersJob Job => Services.GetRequiredService<PendingOrdersJob>();

    public static async Task<TestApp> StartAsync(TestDatabase database, Action<TestAppOptions>? configure = null)
    {
        var options = new TestAppOptions();
        configure?.Invoke(options);
        var logFolder = Path.Combine(Path.GetTempPath(), "order-processing-tests", Guid.NewGuid().ToString("N"));
        var connection = new NpgsqlConnectionStringBuilder(options.ConnectionString ?? database.ConnectionString)
        {
            // Two applications in one process never share a connection.
            ApplicationName = $"app-{Guid.NewGuid():N}"[..20],
        };
        var settings = SettingNames.ToDictionary(name => name, _ => "");
        settings["CurrencyCode"] = "INR";
        settings["ConnectionStrings:Database"] = connection.ConnectionString;
        settings["LogFolder"] = logFolder;
        foreach (var (name, value) in options.Settings)
        {
            settings[name] = value;
        }

        var isFirstStart = !await database.ScalarAsync<bool>("SELECT to_regclass('system_state') IS NOT NULL");
        var factory = new Factory(settings, options);
        try
        {
            factory.UseKestrel(0);
            factory.StartServer();
        }
        catch
        {
            await factory.DisposeAsync();
            TryDelete(logFolder);
            throw;
        }

        var app = new TestApp(database, options, factory, settings["LogFolder"]);
        if (isFirstStart && !options.KeepSamples)
        {
            await database.ExecuteAsync("DELETE FROM products");
        }

        return app;
    }

    /// <summary>Writes a customer into the database and signs in.</summary>
    public async Task<(Caller Caller, Guid Id)> CustomerAsync(string userName = "sample.user")
    {
        var id = await Database.AddAccountAsync(userName);
        return (await Visitor.SignInAsync(userName), id);
    }

    /// <summary>Writes the Admin into the database, if there is none, and signs in.</summary>
    public async Task<(Caller Caller, Guid Id)> AdminAsync()
    {
        var id = await Database.ScalarAsync<Guid?>("SELECT id FROM accounts WHERE role = 'Admin'")
            ?? await Database.AddAccountAsync("admin", "Admin");
        return (await Visitor.SignInAsync("admin"), id);
    }

    /// <summary>Starts one run of the job, checks that it was started, and waits for its end. Gives the number of moved orders.</summary>
    public async Task<int> RunJobAsync()
    {
        var started = Assert.IsType<StartResult.Started>(await Job.TryStartAsync(null, CancellationToken.None));
        return await started.Run.RunAsync(CancellationToken.None);
    }

    /// <summary>All lines of the system log, in their order.</summary>
    public IReadOnlyList<JsonElement> Log(params string[] events) => ReadLog(LogFolder, events);

    public static IReadOnlyList<JsonElement> ReadLog(string folder, params string[] events)
    {
        var entries = new List<JsonElement>();
        foreach (var file in Directory.Exists(folder) ? Directory.GetFiles(folder, "*.log").Order() : Enumerable.Empty<string>())
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            // The last line may still be in writing.
            foreach (var line in text[..(text.LastIndexOf('\n') + 1)].Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                entries.Add(JsonElement.Parse(line));
            }
        }

        return events.Length == 0
            ? entries
            : [.. entries.Where(entry => events.Contains(entry.GetProperty("event").GetString()))];
    }

    /// <summary>Waits in real time until something has happened, at most 10 seconds.</summary>
    public static async Task UntilAsync(Func<Task<bool>> condition, string what, double seconds = 10)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(watch.Elapsed.TotalSeconds < seconds, $"This did not happen within {seconds} seconds: {what}");
            await Task.Delay(15);
        }
    }

    public static Task UntilAsync(Func<bool> condition, string what, double seconds = 10) =>
        UntilAsync(() => Task.FromResult(condition()), what, seconds);

    /// <summary>Stops the application in the normal way. The database stays.</summary>
    public async Task StopAsync()
    {
        if (!_isStopped)
        {
            _isStopped = true;
            await _factory.Services.GetRequiredService<IHost>().StopAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await StopAsync();
        await _factory.DisposeAsync();
        // The program closes its log as the very last step, a moment after the host has stopped.
        await UntilAsync(() => TryDelete(LogFolder), "the log folder can be deleted");
    }

    private static bool TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }

            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private sealed class Factory(IReadOnlyDictionary<string, string> settings, TestAppOptions options) : WebApplicationFactory<Program>
    {
        public Faults Faults { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            foreach (var (name, value) in settings)
            {
                builder.UseSetting(name, value);
            }

            builder.UseEnvironment(options.Environment);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(options.Clock);
                services.AddTransient<IStartupFilter, SourceFilter>();
                services.ConfigureDbContext<AppDbContext>(db => db.AddInterceptors(Faults));
                if (!options.WithJobTimer)
                {
                    services.Remove(services.Single(service => service.ImplementationType == typeof(JobTimer)));
                }

                options.Services?.Invoke(services);
            });
        }
    }
}

/// <summary>The limits of the plan for a test. They only stop a program that hangs.</summary>
public static class Limit
{
    public const int Normal = 60_000;
    public const int LogFiles = 120_000;
    public const int Containers = 300_000;
}

/// <summary>The cases that measure real time run alone.</summary>
[CollectionDefinition(nameof(Alone), DisableParallelization = true)]
public sealed class Alone;
