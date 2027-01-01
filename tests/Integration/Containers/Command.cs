using System.Diagnostics;

namespace OrderProcessing.Tests.Integration.Containers;

/// <summary>What a program has answered.</summary>
public sealed record CommandResult(int ExitCode, string Output, string Errors)
{
    public string All => Output + Errors;

    public CommandResult IsOk()
    {
        Assert.True(ExitCode == 0, $"Exit code {ExitCode}: {All}");
        return this;
    }
}

/// <summary>Runs docker and git.</summary>
public static class Command
{
    // Compose prefers a variable of the computer to the file .env. None of them may reach it from outside.
    private static readonly string[] Names =
    [
        "DB_PASSWORD", "APP_PORT", "TEST_DB_PORT", "CurrencyCode", "AdminPassword", "JobIntervalSeconds", "MinimumOrderAgeSeconds",
        "MaxOrderLines", "MaxLineQuantity", "DefaultPageSize", "MaxPageSize", "SessionIdleSeconds", "SessionMaxSeconds",
        "RequestsPerMinute", "SignInFailuresPerUserName", "SignInFailuresPerSource", "SignInsPerUserName", "SignUpsPerSource", "LogRetentionDays",
        "ASPNETCORE_ENVIRONMENT", "COMPOSE_PROJECT_NAME", "COMPOSE_PROFILES", "COMPOSE_FILE", "COMPOSE_ENV_FILES",
    ];

    /// <summary>The folder of the repository.</summary>
    public static string Root { get; } = FindRoot();

    public static async Task<CommandResult> RunAsync(
        string program, IEnumerable<string> arguments, IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var name in Names)
        {
            start.Environment.Remove(name);
        }

        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{program} did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"{program} {string.Join(' ', arguments)} did not end.");
        }

        return new CommandResult(process.ExitCode, await output, await errors);
    }

    /// <summary>Deletes a folder that git has made. Git protects its files against writing.</summary>
    public static void DeleteFolder(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(folder, recursive: true);
    }

    private static string FindRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "OrderProcessing.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The folder of the repository was not found.");
    }
}
