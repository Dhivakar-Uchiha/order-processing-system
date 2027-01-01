using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using OrderProcessing.Platform;
using OrderProcessing.Tests.Load;

// Measures NFR-001 (TC-075) and NFR-002 (TC-076):  dotnet run --project tests/Load --configuration Release [-- TC-075 | TC-076]
// The exit code is 0 only if at least one case was measured and every measured case is within its limit.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var cases = new (string Id, int Limit, Func<Report, CancellationToken, Task<bool>> Measure)[]
{
    ("TC-075", 480, SpeedOfTheOperationsAsync), ("TC-076", 420, ManyOrdersInOneRunAsync),
};
if (args.Except(cases.Select(one => one.Id)).ToArray() is { Length: > 0 } unknown)
{
    Console.Error.WriteLine($"Unknown: {string.Join(", ", unknown)}. Give {string.Join(" or ", cases.Select(one => one.Id))}, or nothing for all.");
    return 2;
}

if (typeof(AppSettings).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration != "Release")
{
    Console.Error.WriteLine("Only a Release build is measured: dotnet run --project tests/Load --configuration Release");
    return 2;
}

// Ctrl+C and the limit of a case end its waits. So the case removes its container and its process itself before the program ends.
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, press) =>
{
    press.Cancel = true;
    stop.Cancel();
};

var report = new Report();
var results = new List<bool>();
foreach (var (id, limit, measure) in cases.Where(one => args.Length == 0 || args.Contains(one.Id)))
{
    report.Write($"\n## {id}\n");
    using var end = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
    end.CancelAfter(TimeSpan.FromSeconds(limit));
    bool isWithin;
    try
    {
        isWithin = await measure(report, end.Token);
    }
    // Not only OperationCanceledException: Ctrl+C also reaches the application and docker, which then break off on their own.
    catch (Exception) when (end.IsCancellationRequested)
    {
        Console.Error.WriteLine(stop.IsCancellationRequested ? $"{id} was stopped." : $"{id} did not end within {limit} seconds.");
        return 1;
    }

    report.Write($"\n**{id}: {(isWithin ? "passed" : "FAILED")}**");
    results.Add(isWithin);
}

Console.WriteLine($"\nSaved in {report.Save()}");
return results.Count > 0 && results.TrueForAll(isWithin => isWithin) ? 0 : 1;

static async Task<bool> SpeedOfTheOperationsAsync(Report report, CancellationToken end)
{
    const double Limit = 300;
    await using var database = await PrepareAsync(pendingOrders: 0, end);
    await WriteDatabaseAsync(report, database);
    await using var application = await ApplicationProcess.StartAsync(database.ConnectionString, requestsPerMinute: 10_000, end);
    await application.FirstRunAsync(TimeSpan.FromSeconds(60));

    var callers = new Callers(application.Address);
    await callers.RunAsync(warmUp: TimeSpan.FromSeconds(20), measured: TimeSpan.FromMinutes(2), end);

    report.Write($"{LoadDatabase.Orders:N0} orders, {Callers.Customers} customers and 1 Admin at once, 20 s to warm up, 120 s measured.\n");
    report.Write("| Operation | n | 50 of 100 | 95 of 100 | 99 of 100 | longest | limit |\n|---|---|---|---|---|---|---|");
    var times = callers.Times;
    var isWithin = true;
    foreach (var operation in (string[])["create", "read", "list", "cancel", "list (Admin, all)", "list (Admin, filter)"])
    {
        var sorted = times.GetValueOrDefault(operation, []);
        var isGood = sorted.Length >= 100 && At(sorted, 0.95) <= Limit;
        isWithin &= isGood;
        report.Write(sorted.Length == 0
            ? $"| {operation} | 0 | | | | | MISSED |"
            : $"| {operation} | {sorted.Length} | {At(sorted, 0.5):F1} ms | {At(sorted, 0.95):F1} ms | {At(sorted, 0.99):F1} ms | {sorted[^1]:F1} ms | {(isGood ? "kept" : "MISSED")} |");
    }

    report.Write($"\nUnexpected answers: {callers.Unexpected.Values.Sum()} {string.Join(", ", callers.Unexpected)}");
    report.Write($"Job runs during the measurement: {application.CountInLog("job_started") - 1}");
    await WritePlansAsync(report, database);
    return isWithin && callers.Unexpected.Count == 0;
}

static async Task<bool> ManyOrdersInOneRunAsync(Report report, CancellationToken end)
{
    const int Pending = 10_000;
    await using var database = await PrepareAsync(Pending, end);
    await WriteDatabaseAsync(report, database);
    report.Write("\nOne batch of the job:\n");
    await WritePlanAsync(report, database, Plans.JobBatch);

    await using var application = await ApplicationProcess.StartAsync(database.ConnectionString, requestsPerMinute: null, end);
    var (milliseconds, moved) = await application.FirstRunAsync(TimeSpan.FromSeconds(180));
    var left = (await database.ReadAsync("SELECT count(*) FROM orders WHERE status = 'PENDING'"))[0];

    report.Write($"\n{LoadDatabase.Orders:N0} other orders. Moved in one run: {moved:N0} in {milliseconds / 1000:F2} s. Still PENDING: {left}. Limit: 60 s.");
    return moved == Pending && left == "0" && milliseconds <= 60_000;
}

// The application itself makes the tables. Then it is stopped, and the data are written directly.
static async Task<LoadDatabase> PrepareAsync(int pendingOrders, CancellationToken end)
{
    var database = await LoadDatabase.StartAsync(end);
    try
    {
        await using (var application = await ApplicationProcess.StartAsync(database.ConnectionString, requestsPerMinute: null, end))
        {
            await application.FirstRunAsync(TimeSpan.FromSeconds(60));
        }

        await database.FillAsync(pendingOrders);
        return database;
    }
    catch
    {
        await database.DisposeAsync();
        throw;
    }
}

static async Task WriteDatabaseAsync(Report report, LoadDatabase database)
{
    var facts = await database.ReadAsync(
        "SELECT version() UNION ALL SELECT 'fsync ' || current_setting('fsync') || ', synchronous_commit ' || current_setting('synchronous_commit') || ', shared_buffers ' || current_setting('shared_buffers')");
    report.Write(string.Join("; ", facts) + "; container with 512 MB\n");
}

static async Task WritePlansAsync(Report report, LoadDatabase database)
{
    report.Write("\nIndexes and how often the load has used them:\n");
    foreach (var line in await database.ReadAsync(
        "SELECT '- ' || indexrelname || ': ' || idx_scan FROM pg_stat_user_indexes WHERE schemaname = 'public' ORDER BY relname, indexrelname"))
    {
        report.Write(line);
    }

    foreach (var (name, sql) in Plans.Lists)
    {
        report.Write($"\n{name}:\n");
        await WritePlanAsync(report, database, sql);
    }
}

static async Task WritePlanAsync(Report report, LoadDatabase database, string sql)
{
    report.Write("```");
    foreach (var line in await database.ReadAsync($"EXPLAIN (ANALYZE, BUFFERS) {sql}"))
    {
        report.Write(line);
    }

    report.Write("```");
}

// The time at place ceil(share x n), as NFR-001 wants it.
static double At(double[] sorted, double share) => sorted[(int)Math.Ceiling(share * sorted.Length) - 1];

/// <summary>The queries of the application, as EF Core and the job send them.</summary>
internal static class Plans
{
    private const string Columns = "SELECT id, created_at, customer_id, request_key, status, total, updated_at FROM orders";
    private const string Customer = "customer_id = (SELECT id FROM accounts WHERE user_name_key = 'customer.50')";
    private const string FirstPage = "ORDER BY created_at DESC, id DESC LIMIT 20 OFFSET 0";

    public static readonly (string Name, string Sql)[] Lists =
    [
        ("List of a customer", $"{Columns} WHERE {Customer} {FirstPage}"),
        ("Count for a customer", $"SELECT count(*)::int FROM orders WHERE {Customer}"),
        ("List of a customer with a filter", $"{Columns} WHERE {Customer} AND status = 'SHIPPED' {FirstPage}"),
        ("List of the Admin", $"{Columns} {FirstPage}"),
        ("Count for the Admin", "SELECT count(*)::int FROM orders"),
        ("List of the Admin with a filter", $"{Columns} WHERE status = 'SHIPPED' {FirstPage}"),
        ("Count for the Admin with a filter", "SELECT count(*)::int FROM orders WHERE status = 'SHIPPED'"),
    ];

    public const string JobBatch =
        """
        WITH due AS (
          SELECT id FROM orders WHERE status = 'PENDING' AND created_at <= now()
          ORDER BY created_at, id LIMIT 1000 FOR UPDATE
        )
        UPDATE orders o SET status = 'PROCESSING', updated_at = now() FROM due WHERE o.id = due.id RETURNING o.id
        """;
}

/// <summary>Writes to the console and into a file. It names the computer only by its kind, never by its name or user.</summary>
internal sealed class Report
{
    private readonly List<string> _lines = [];
    private readonly DateTime _start = DateTime.UtcNow;

    public Report()
    {
        Write($"# Measured speed\n\nStart: {_start:dd/MM/yyyy HH:mm} UTC");
        Write($"Computer: {Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "processor unknown"}, {Environment.ProcessorCount} processors, "
            + $"{GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024 * 1024):F0} GB memory, {RuntimeInformation.OSDescription}, {RuntimeInformation.FrameworkDescription}, Release build");
    }

    public void Write(string line)
    {
        _lines.Add(line);
        Console.WriteLine(line);
    }

    public string Save()
    {
        var folder = Directory.CreateDirectory(Path.Combine("artifacts", "load"));
        var file = Path.Combine(folder.ToString(), $"{_start:yyyyMMdd_HHmmss}.md");
        File.WriteAllLines(file, _lines);
        return file;
    }
}
