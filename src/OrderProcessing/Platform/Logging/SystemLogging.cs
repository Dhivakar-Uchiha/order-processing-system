using Serilog;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Events;
using Serilog.Filters;

namespace OrderProcessing.Platform.Logging;

/// <summary>Builds the system log: lines of JSON in one file for each hour (D-007).</summary>
public static class SystemLogging
{
    private const string LifetimeSource = "Microsoft.Hosting.Lifetime";
    private static readonly TimeSpan TimeBetweenFailureMessages = TimeSpan.FromMinutes(1);
    private static long _lastFailureMessage = long.MinValue;

    public static Logger Create(AppSettings settings, RollingInterval interval = RollingInterval.Hour)
    {
        SelfLog.Enable(_ => TellAboutFailure());

        return new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("System", LogEventLevel.Warning)
            .MinimumLevel.Override(LifetimeSource, LogEventLevel.Information)
            .Enrich.FromLogContext()
            .WriteTo.File(
                new LogEntryFormatter(RequestInfo.NewReferenceNumber()),
                Path.Combine(settings.LogFolder, "system-.log"),
                rollingInterval: interval,
                // Files are removed by their age (NFR-010), and never by their number or their size.
                retainedFileTimeLimit: TimeSpan.FromDays(settings.LogRetentionDays),
                retainedFileCountLimit: null,
                fileSizeLimitBytes: null)
            // The console shows only that the program starts and stops. Docker would keep more for too long.
            .WriteTo.Logger(console => console
                .Filter.ByIncludingOnly(Matching.FromSource(LifetimeSource))
                .WriteTo.Console(outputTemplate: "{Message:lj}{NewLine}"))
            .CreateLogger();
    }

    /// <summary>The text of Serilog can hold the entry itself, so only a fixed text is shown, at most once a minute.</summary>
    private static void TellAboutFailure()
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastFailureMessage);
        if ((last == long.MinValue || now - last >= TimeBetweenFailureMessages.TotalMilliseconds)
            && Interlocked.CompareExchange(ref _lastFailureMessage, now, last) == last)
        {
            Console.Error.WriteLine("The system log cannot be written. Check the setting LogFolder and the free space. Requests are still answered.");
        }
    }
}
