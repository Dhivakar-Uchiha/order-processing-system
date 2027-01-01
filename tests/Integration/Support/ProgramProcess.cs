using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using OrderProcessing.Platform;

namespace OrderProcessing.Tests.Integration.Support;

/// <summary>The real program as a process of its own, with its own port and its own log folder.</summary>
public sealed partial class ProgramProcess : IAsyncDisposable
{
    private static readonly string[] Inherited =
    [
        "JobIntervalSeconds", "MinimumOrderAgeSeconds", "CurrencyCode", "MaxOrderLines", "MaxLineQuantity", "DefaultPageSize",
        "MaxPageSize", "SessionIdleSeconds", "SessionMaxSeconds", "RequestsPerMinute", "SignInFailuresPerUserName",
        "SignInFailuresPerSource", "SignInsPerUserName", "SignUpsPerSource", "LogRetentionDays", "AdminPassword", "LogFolder",
        "ConnectionStrings__Database", "ConnectionStrings__TestDatabase", "DB_PASSWORD", "ASPNETCORE_HTTP_PORTS",
    ];

    private readonly Process _process;
    private readonly StringBuilder _console = new();
    private readonly TaskCompletionSource<Uri> _address = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private ProgramProcess(Process process, string logFolder)
    {
        _process = process;
        LogFolder = logFolder;
    }

    public string LogFolder { get; }
    public HttpClient Http { get; } = new();
    public Caller Visitor => new(Http);
    public bool HasExited => _process.HasExited;
    public int ExitCode => _process.ExitCode;

    /// <summary>Everything that the program has written to the console.</summary>
    public string Console
    {
        get
        {
            lock (_console)
            {
                return _console.ToString();
            }
        }
    }

    /// <param name="settings">Null as a value leaves the setting out. CurrencyCode is INR if it is not given.</param>
    public static ProgramProcess Start(string? connectionString, params (string Name, string? Value)[] settings)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(typeof(AppSettings).Assembly.Location);
        foreach (var name in Inherited)
        {
            start.Environment.Remove(name);
        }

        var logFolder = Path.Combine(Path.GetTempPath(), "order-processing-tests", Guid.NewGuid().ToString("N"));
        start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["CurrencyCode"] = "INR";
        start.Environment["LogFolder"] = logFolder;
        start.Environment["ConnectionStrings__Database"] = connectionString;
        foreach (var (name, value) in settings)
        {
            if (value is null)
            {
                start.Environment.Remove(name);
            }
            else
            {
                start.Environment[name] = value;
            }
        }

        var program = new ProgramProcess(new Process { StartInfo = start, EnableRaisingEvents = true }, logFolder);
        program._process.OutputDataReceived += (_, line) => program.Read(line.Data);
        program._process.ErrorDataReceived += (_, line) => program.Read(line.Data);
        program._process.Exited += (_, _) => program._address.TrySetException(
            new InvalidOperationException($"The program has ended. Its console: {program.Console}"));
        program._process.Start();
        program._process.BeginOutputReadLine();
        program._process.BeginErrorReadLine();
        return program;
    }

    /// <summary>Waits until the port is open. If that does not happen in time, the program is ended, because nobody else can do it.</summary>
    public async Task<ProgramProcess> RunningAsync()
    {
        try
        {
            Http.BaseAddress = await _address.Task.WaitAsync(TimeSpan.FromSeconds(30));
            return this;
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    /// <summary>Waits until the program has ended by itself, and gives its exit code.</summary>
    public async Task<int> EndedAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        await _process.WaitForExitAsync(limit.Token);
        return _process.ExitCode;
    }

    /// <summary>The program breaks off at once, without a chance to finish anything.</summary>
    public async Task KillAsync()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
        }

        await _process.WaitForExitAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _ = _address.Task.Exception;
        await KillAsync();
        Http.Dispose();
        _process.Dispose();
        if (Directory.Exists(LogFolder))
        {
            Directory.Delete(LogFolder, recursive: true);
        }
    }

    private void Read(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (_console)
        {
            _console.AppendLine(line);
        }

        if (ListeningLine().Match(line) is { Success: true } match)
        {
            _address.TrySetResult(new Uri(match.Groups[1].Value));
        }
    }

    [GeneratedRegex(@"Now listening on: (http://\S+)")]
    private static partial Regex ListeningLine();
}
