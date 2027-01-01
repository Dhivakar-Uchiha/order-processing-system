namespace OrderProcessing.Platform.Logging;

/// <summary>
/// Every entry that this application writes into the system log. The list of fields is fixed here, so that no
/// password, token, typed name, body or address can get into it (SEC-017).
/// </summary>
public static partial class SystemLog
{
    /// <summary>The name of the field that connects all entries of one request or one run.</summary>
    public const string ReferenceNumber = "ReferenceNumber";

    /// <summary>All entries that are written until the scope ends hold this reference number, also those of the framework.</summary>
    public static IDisposable? BeginReference(this ILogger logger, string referenceNumber) =>
        logger.BeginScope(new Dictionary<string, object> { [ReferenceNumber] = referenceNumber });

    [LoggerMessage(EventId = 1, EventName = "request_finished", Level = LogLevel.Information,
        Message = "Request finished: {Method} {Route} {Status} {DurationMs} {AccountId}")]
    public static partial void RequestFinished(
        this ILogger logger, string method, string? route, int status, double durationMs, Guid? accountId);

    [LoggerMessage(EventId = 2, EventName = "request_failed", Level = LogLevel.Error,
        Message = "Request failed: {Method} {Route} {Status} {DurationMs} {AccountId}")]
    public static partial void RequestFailed(
        this ILogger logger, Exception failure, string method, string? route, int status, double durationMs, Guid? accountId);

    [LoggerMessage(EventId = 3, EventName = "no_admin", Level = LogLevel.Warning,
        Message = "No Admin exists, and AdminPassword is not set. Nobody can ship an order or change a product")]
    public static partial void NoAdmin(this ILogger logger);

    [LoggerMessage(EventId = 4, EventName = "job_started", Level = LogLevel.Information, Message = "Job started")]
    public static partial void JobStarted(this ILogger logger);

    [LoggerMessage(EventId = 5, EventName = "job_finished", Level = LogLevel.Information,
        Message = "Job finished: {DurationMs} {MovedOrders}")]
    public static partial void JobFinished(this ILogger logger, double durationMs, int movedOrders);

    [LoggerMessage(EventId = 6, EventName = "job_skipped", Level = LogLevel.Information, Message = "Job skipped: {Reason}")]
    public static partial void JobSkipped(this ILogger logger, string reason);

    [LoggerMessage(EventId = 7, EventName = "job_failed", Level = LogLevel.Error,
        Message = "Job failed: {Reason} {DurationMs} {MovedOrders}")]
    public static partial void JobFailed(
        this ILogger logger, Exception? failure, string reason, double durationMs, int movedOrders);

    [LoggerMessage(EventId = 8, EventName = "audit_entry_not_written", Level = LogLevel.Error,
        Message = "An audit entry could not be written: {Kind}")]
    public static partial void AuditEntryNotWritten(this ILogger logger, Exception failure, string kind);

    [LoggerMessage(EventId = 10, EventName = "connection_not_closed", Level = LogLevel.Warning,
        Message = "The connection of a run could not be closed in the normal way")]
    public static partial void ConnectionNotClosed(this ILogger logger, Exception failure);

    // The sign @ keeps the settings as fields of their own.
    private static readonly Action<ILogger, string, IReadOnlyDictionary<string, object>, Exception?> WriteSystemStarted =
        LoggerMessage.Define<string, IReadOnlyDictionary<string, object>>(
            LogLevel.Information, new EventId(9, "system_started"), "System started: {Version} {@Settings}");

    public static void SystemStarted(this ILogger logger, string version, AppSettings settings) =>
        WriteSystemStarted(logger, version, settings.WithoutSecrets(), null);
}
