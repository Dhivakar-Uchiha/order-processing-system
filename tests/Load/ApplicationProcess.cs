using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using OrderProcessing.Platform;

namespace OrderProcessing.Tests.Load;

/// <summary>The real program with its default settings, apart from those that are given.</summary>
public sealed partial class ApplicationProcess : IAsyncDisposable
{
    private readonly Process _process;
    private readonly string _logFolder = Directory.CreateTempSubdirectory("order-load-").FullName;
    private readonly TaskCompletionSource<Uri> _address = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationToken _end;

    private ApplicationProcess(string connectionString, int? requestsPerMinute, CancellationToken end)
    {
        _end = end;
        var start = new ProcessStartInfo("dotnet", [typeof(AppSettings).Assembly.Location])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var name in start.Environment.Keys.Where(name => typeof(AppSettings).GetProperty(name) is not null).ToArray())
        {
            start.Environment.Remove(name);
        }

        start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["CurrencyCode"] = "INR";
        start.Environment["LogFolder"] = _logFolder;
        start.Environment["ConnectionStrings__Database"] = connectionString;
        if (requestsPerMinute is { } limit)
        {
            start.Environment["RequestsPerMinute"] = $"{limit}";
        }

        _process = new Process { StartInfo = start, EnableRaisingEvents = true };
        _process.OutputDataReceived += (_, line) =>
        {
            if (ListeningLine().Match(line.Data ?? "") is { Success: true } match)
            {
                _address.TrySetResult(new Uri(match.Groups[1].Value));
            }
        };
        _process.ErrorDataReceived += (_, _) => { };
        _process.Exited += (_, _) => _address.TrySetException(new InvalidOperationException("The application has ended."));
        _process.Start();
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    public Uri Address => _address.Task.Result;

    /// <param name="end">Ends every wait for the program.</param>
    public static async Task<ApplicationProcess> StartAsync(string connectionString, int? requestsPerMinute, CancellationToken end)
    {
        var application = new ApplicationProcess(connectionString, requestsPerMinute, end);
        try
        {
            await application._address.Task.WaitAsync(TimeSpan.FromSeconds(60), end);
            return application;
        }
        catch
        {
            await application.DisposeAsync();
            throw;
        }
    }

    /// <summary>Waits for the end of the first job run and gives its entry in the system log.</summary>
    public async Task<(double Milliseconds, int Moved)> FirstRunAsync(TimeSpan limit)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < limit)
        {
            foreach (var entry in ReadLog())
            {
                switch (entry.GetProperty("event").GetString())
                {
                    case "job_finished":
                        return (entry.GetProperty("durationMs").GetDouble(), entry.GetProperty("movedOrders").GetInt32());
                    case "job_failed":
                        throw new InvalidOperationException($"The job has failed: {entry}");
                }
            }

            await Task.Delay(100, _end);
        }

        throw new TimeoutException($"The job did not end within {limit.TotalSeconds} seconds.");
    }

    public int CountInLog(string name) => ReadLog().Count(entry => entry.GetProperty("event").GetString() == name);

    public async ValueTask DisposeAsync()
    {
        _ = _address.Task.Exception;
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
        }

        await _process.WaitForExitAsync();
        _process.Dispose();
        Directory.Delete(_logFolder, recursive: true);
    }

    private IEnumerable<JsonElement> ReadLog()
    {
        foreach (var file in Directory.GetFiles(_logFolder, "*.log").Order())
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            foreach (var line in text[..(text.LastIndexOf('\n') + 1)].Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                yield return JsonElement.Parse(line);
            }
        }
    }

    [GeneratedRegex(@"Now listening on: (http://\S+)")]
    private static partial Regex ListeningLine();
}
