using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using OrderProcessing.Platform;
using OrderProcessing.Platform.Logging;
using OrderProcessing.Tests.Integration.Support;
using Serilog;

namespace OrderProcessing.Tests.Integration;

public sealed class SystemLogTests
{
    private static readonly string[] FieldsOfEveryLine = ["time", "level", "event", "referenceNumber"];

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_078_Reference_number_and_fields_of_the_log()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = await TestApp.StartAsync(database, options => options.Settings["SignUpsPerSource"] = "1");
        var product = await database.AddProductAsync();
        var (customer, customerId) = await app.CustomerAsync();
        var (admin, adminId) = await app.AdminAsync();
        var shipped = await database.AddOrderAsync(customerId, product, "SHIPPED");

        var changed = (await admin.SetPriceAsync(product, 12.00m)).IsOk();
        const string Sent = "0123456789abcdef0123456789abcdef";
        var withOwnNumber = (await customer.SendAsync(HttpMethod.Get, "/api/products", null, ("X-Reference-Number", Sent))).IsOk();
        (await app.Visitor.SignUpAsync("other.user")).IsCreated();
        var refused = new List<Answer>
        {
            (await customer.GetAsync("/api/products?page=0")).IsRefused(400, "invalid_input"),
            (await app.Visitor.SendAsync(HttpMethod.Get, "/api/products", null, ("X-Reference-Number", Sent))).IsRefused(401, "not_signed_in"),
            (await customer.DeactivateAsync(product)).IsRefused(403, "not_allowed"),
            (await customer.ReadOrderAsync(Guid.NewGuid())).IsRefused(404, "not_found"),
            (await customer.CancelAsync(shipped)).IsRefused(409, "wrong_status"),
            (await customer.PostAsync("/api/orders", new string(' ', 300 * 1024))).IsRefused(413, "request_too_large"),
            (await customer.PostAsync("/api/orders", new StringContent("text", Encoding.UTF8, "text/plain"))).IsRefused(415, "unsupported_media_type"),
            (await app.Visitor.SignUpAsync("third.user")).IsRefused(429, "too_many_requests"),
        };
        await database.RefuseAuditAsync();
        refused.Add((await admin.SetPriceAsync(product, 13.00m)).IsRefused(500, "unexpected_failure"));
        await database.AllowAuditAsync();
        app.Faults.BeforeOpen = _ => throw new System.Net.Sockets.SocketException(10061);
        refused.Add((await customer.GetAsync("/api/products")).IsRefused(503, "database_not_available"));
        app.Faults.BeforeOpen = null;

        // The form of each answer, and that header and body hold the same number, is checked by Answer itself.
        var numbers = refused.Append(changed).Append(withOwnNumber).Select(answer => answer.ReferenceNumber).ToList();
        Assert.Equal(12, numbers.Distinct().Count());
        Assert.DoesNotContain(Sent, numbers);

        bool HasEntry(Answer answer) => app.Log("request_finished", "request_failed").Any(entry =>
            NumberOf(entry) == answer.ReferenceNumber && entry.GetProperty("status").GetInt32() == answer.Status);
        foreach (var answer in refused.Append(changed).Append(withOwnNumber))
        {
            await TestApp.UntilAsync(() => HasEntry(answer), $"the answer {answer.Status} is in the system log");
        }

        var audit = Assert.Single(await database.AuditAsync("product_price_changed"));
        Assert.Equal((changed.ReferenceNumber, adminId), ((string?)audit["reference_number"], (Guid?)audit["account_id"]));

        var lines = app.Log();
        Assert.All(lines, line =>
        {
            Assert.Equal(FieldsOfEveryLine, Answer.FieldsOf(line).Take(4));
            Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?Z$", line.GetProperty("time").GetString());
            Assert.Contains(line.GetProperty("level").GetString(), new[] { "Information", "Warning", "Error" });
            Assert.NotEmpty(line.GetProperty("event").GetString()!);
            Assert.Matches("^[0-9a-f]{32}$", NumberOf(line));
        });
        Assert.DoesNotContain(lines, line => NumberOf(line) == Sent);

        // The framework writes too: ASP.NET Core at the start, and EF Core about the statement that failed.
        Assert.Contains(lines, line => line.GetProperty("event").GetString() == "ListeningOnAddress");
        Assert.Contains(lines, line => line.GetProperty("event").GetString()!.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
            && NumberOf(line) == refused[8].ReferenceNumber);
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_079_The_system_log_cannot_be_written()
    {
        await using var database = await TestDatabase.CreateAsync();
        var file = Path.GetTempFileName();
        try
        {
            await using var program = await ProgramProcess.Start(
                database.ConnectionString, ("LogFolder", file), ("JobIntervalSeconds", "1")).RunningAsync();
            (await program.Visitor.SignUpAsync("sample.user")).IsCreated();
            var customer = await program.Visitor.SignInAsync("sample.user");
            var product = await database.ScalarAsync<Guid>("SELECT id FROM products WHERE price = 10.50");
            var order = (await customer.OrderAsync(null, (product, 1, 10.50m))).IsCreated();
            await TestApp.UntilAsync(async () => await database.StatusOfAsync(order.Id) == "PROCESSING", "the job moves the order");
            (await customer.ReadOrderAsync(order.Id)).IsOk();

            Assert.Contains("The system log cannot be written", program.Console, StringComparison.Ordinal);
            foreach (var content in new[] { "referenceNumber", "request_finished", "job_finished", "system_started", "RequestFinished", order.ReferenceNumber })
            {
                Assert.DoesNotContain(content, program.Console, StringComparison.OrdinalIgnoreCase);
            }

            Assert.Equal(0, new FileInfo(file).Length);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact(Timeout = Limit.Normal)]
    public async Task TC_124_Nothing_sensitive_in_both_logs()
    {
        await using var database = await TestDatabase.CreateAsync();
        using var console = new ConsoleCopy();
        await using var app = await TestApp.StartAsync(database, options => options.Settings["AdminPassword"] = "secret-mark-8101");
        var product = await database.AddProductAsync();
        const string Source = "192.0.2.77";
        var visitor = app.Visitor.From(Source);

        (await visitor.SignUpAsync("name-mark-8102", "password-mark-8103")).IsCreated();
        var customer = await visitor.SignInAsync("name-mark-8102", "password-mark-8103");
        var admin = await visitor.SignInAsync("admin", "secret-mark-8101");
        (await visitor.TrySignInAsync("name-mark-8104", "password-mark-8105")).IsRefused(401, "sign_in_failed");
        (await visitor.TrySignInAsync("name-mark-8102", "password-mark-8106")).IsRefused(401, "sign_in_failed");
        (await customer.OrderAsync("key-mark-8107", (product, 1, 10.50m))).IsCreated();

        // The database itself repeats the values in its message, so this failure holds the marks.
        await database.ExecuteAsync(
            """
            CREATE FUNCTION repeat_values() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'refused: %', NEW USING DETAIL = NEW::text; END $$;
            CREATE TRIGGER repeat_values BEFORE INSERT ON products FOR EACH ROW EXECUTE FUNCTION repeat_values();
            CREATE TRIGGER repeat_values BEFORE INSERT ON orders FOR EACH ROW EXECUTE FUNCTION repeat_values();
            """);
        (await customer.OrderAsync("key-mark-8108", (product, 1, 10.50m))).IsRefused(500, "unexpected_failure");
        (await admin.PostAsync("/api/products", new { name = "product-mark-8109", price = 1.00m })).IsRefused(500, "unexpected_failure");
        app.Faults.BeforeCommand = command => command.CommandText.Contains("FROM orders", StringComparison.Ordinal)
            ? throw Faults.Postgres("XX000", "failed for page 810000000000000010")
            : Task.CompletedTask;
        var last = (await customer.GetAsync("/api/orders?page=810000000000000010")).IsRefused(500, "unexpected_failure");
        app.Faults.BeforeCommand = null;
        await TestApp.UntilAsync(
            () => app.Log("request_failed").Any(entry => NumberOf(entry) == last.ReferenceNumber), "the last failure is in the system log");

        await using var wrong = ProgramProcess.Start(database.ConnectionString, ("AdminPassword", "mark-811111"));
        Assert.Equal(1, await wrong.EndedAsync());

        // The control mark goes into each of the three places, so a search in a wrong place would be noticed.
        const string Control = "c0c0c0c0c0c0c0c0c0c0c0c0c0c0c0c0";
        await File.WriteAllTextAsync(Path.Combine(app.LogFolder, "system-control.log"), Control);
        Console.WriteLine(Control);
        await database.ExecuteAsync(
            "INSERT INTO audit_entries (at, kind, actor, reference_number) VALUES (now(), 'product_created', 'system', $1)", Control);

        var key = await database.ScalarAsync<byte[]>("SELECT signing_key FROM system_state");
        string[] sensitive =
        [
            "mark-81", "810000000000000010", Source, customer.Token!, customer.Token!.Split('.')[2], admin.Token!, admin.Token!.Split('.')[2],
            Convert.ToBase64String(key), Convert.ToHexString(key), "$argon2",
        ];
        foreach (var (place, text) in new[]
        {
            ("system log", ReadAll(app.LogFolder)),
            ("console", console.Text + wrong.Console),
            ("audit entries", await database.ScalarAsync<string>("SELECT string_agg(e::text, E'\n') FROM audit_entries e")),
        })
        {
            Assert.True(text.Contains(Control, StringComparison.Ordinal), $"The control mark is not found in the {place}.");
            Assert.All(sensitive, mark => Assert.False(text.Contains(mark, StringComparison.OrdinalIgnoreCase), $"{mark} is in the {place}."));
        }

        Assert.Contains("AdminPassword", wrong.Console, StringComparison.Ordinal);
    }

    private static string? NumberOf(JsonElement entry) => entry.GetProperty("referenceNumber").GetString();

    private static string ReadAll(string folder)
    {
        var all = new StringBuilder();
        foreach (var file in Directory.GetFiles(folder))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            all.Append(reader.ReadToEnd());
        }

        return all.ToString();
    }

    /// <summary>Keeps a copy of what this process writes to the console while the test runs.</summary>
    private sealed class ConsoleCopy : IDisposable
    {
        private readonly TextWriter _out = Console.Out;
        private readonly TextWriter _error = Console.Error;
        private readonly StringBuilder _text = new();

        public ConsoleCopy()
        {
            Console.SetOut(new Copy(_out, _text));
            Console.SetError(new Copy(_error, _text));
        }

        public string Text
        {
            get
            {
                lock (_text)
                {
                    return _text.ToString();
                }
            }
        }

        public void Dispose()
        {
            Console.SetOut(_out);
            Console.SetError(_error);
        }

        private sealed class Copy(TextWriter inner, StringBuilder text) : TextWriter
        {
            public override Encoding Encoding => inner.Encoding;

            public override void Write(char value)
            {
                lock (text)
                {
                    text.Append(value);
                }

                inner.Write(value);
            }

            public override void Write(string? value)
            {
                lock (text)
                {
                    text.Append(value);
                }

                inner.Write(value);
            }

            public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

            public override void WriteLine(string? value) => Write(value + Environment.NewLine);
        }
    }
}

/// <summary>Waits for the next file of the log in real time, so it runs alone.</summary>
[Collection(nameof(Alone))]
public sealed class SystemLogFilesTests
{
    [Fact(Timeout = Limit.LogFiles)]
    public async Task TC_080_Old_log_files()
    {
        await using var database = await TestDatabase.CreateAsync();
        var folder = Path.Combine(Path.GetTempPath(), "order-processing-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string Add(DateTime time)
        {
            var file = Path.Combine(folder, $"system-{time.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture)}.log");
            File.WriteAllText(file, "");
            return file;
        }

        // Serilog names its files by the local time of the computer.
        var now = DateTime.Now;
        var tooOld = Add(now.AddDays(-11));
        string[] kept = [Add(now.AddDays(-9)), .. Enumerable.Range(1, 40).Select(minutes => Add(now.AddMinutes(-minutes)))];

        await using var app = await TestApp.StartAsync(database, options =>
        {
            options.Settings["LogFolder"] = folder;
            options.Settings["LogRetentionDays"] = "10";
            options.Services = services =>
            {
                var settings = (AppSettings)services.Single(service => service.ServiceType == typeof(AppSettings)).ImplementationInstance!;
                services.AddSerilog(SystemLogging.Create(settings, RollingInterval.Minute), dispose: true);
            };
        });
        await database.ExecuteAsync(
            "INSERT INTO audit_entries (at, kind, actor, reference_number) VALUES (now() - interval '400 days', 'product_created', 'job', repeat('0', 32))");

        Assert.False(File.Exists(tooOld));
        Assert.All(kept, file => Assert.True(File.Exists(file), $"{file} is gone after the start."));
        var ofTheStart = Assert.Single(FilesWithText(folder));

        var added = Add(now.AddDays(-12));
        await TestApp.UntilAsync(
            async () =>
            {
                await Task.Delay(500);
                await app.Visitor.GetAsync("/x");
                return FilesWithText(folder).Any(file => file != ofTheStart);
            },
            "the next log file begins", 65);

        await TestApp.UntilAsync(() => !File.Exists(added), "the added file is removed with the next one");
        Assert.All(kept, file => Assert.True(File.Exists(file), $"{file} is gone after the next file began."));
        Assert.Equal(1, await database.CountAsync("audit_entries", "at < now() - interval '399 days'"));
    }

    private static string[] FilesWithText(string folder) => [.. Directory.GetFiles(folder).Where(file => new FileInfo(file).Length > 0)];
}
