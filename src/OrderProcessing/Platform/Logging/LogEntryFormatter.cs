using System.Globalization;
using System.Text;
using System.Text.Json;
using Npgsql;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Parsing;

namespace OrderProcessing.Platform.Logging;

/// <summary>
/// Writes one entry as one line of JSON. Entries of this application show their own fields. Entries of ASP.NET Core
/// and EF Core show only the text of their template without its values, and a failure shows only its type and its
/// stack, because values and messages can repeat what a caller has sent (SEC-017).
/// </summary>
/// <param name="ownReferenceNumber">For entries outside a request or a run, for example those of the start.</param>
public sealed class LogEntryFormatter(string ownReferenceNumber) : ITextFormatter
{
    private const string OwnNamespace = "OrderProcessing";

    public void Format(LogEvent logEvent, TextWriter output)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("time", logEvent.Timestamp.UtcDateTime);
            json.WriteString("level", logEvent.Level.ToString());
            json.WriteString("event", EventName(logEvent));
            json.WriteString("referenceNumber", Text(logEvent, SystemLog.ReferenceNumber) ?? ownReferenceNumber);

            if (Text(logEvent, "SourceContext") is { } source && IsOwn(source))
            {
                WriteOwnFields(json, logEvent);
            }
            else
            {
                json.WriteString("message", logEvent.MessageTemplate.Text);
            }

            WriteFailure(json, logEvent.Exception);
            json.WriteEndObject();
        }

        output.WriteLine(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
    }

    private static bool IsOwn(string source) =>
        source == OwnNamespace || source.StartsWith(OwnNamespace + ".", StringComparison.Ordinal);

    private static string EventName(LogEvent logEvent)
    {
        if (logEvent.Properties.TryGetValue("EventId", out var value) && value is StructureValue eventId
            && eventId.Properties.FirstOrDefault(p => p.Name == "Name")?.Value is ScalarValue { Value: string { Length: > 0 } name })
        {
            return name;
        }

        return Text(logEvent, "SourceContext") ?? "unnamed";
    }

    private static string? Text(LogEvent logEvent, string name) =>
        logEvent.Properties.TryGetValue(name, out var value) && value is ScalarValue { Value: string text } ? text : null;

    private static void WriteOwnFields(Utf8JsonWriter json, LogEvent logEvent)
    {
        foreach (var token in logEvent.MessageTemplate.Tokens.OfType<PropertyToken>())
        {
            if (logEvent.Properties.TryGetValue(token.PropertyName, out var value))
            {
                json.WritePropertyName(JsonNamingPolicy.CamelCase.ConvertName(token.PropertyName));
                WriteValue(json, value);
            }
        }
    }

    private static void WriteValue(Utf8JsonWriter json, LogEventPropertyValue value)
    {
        switch (value)
        {
            case ScalarValue { Value: null }:
                json.WriteNullValue();
                break;
            case ScalarValue { Value: int number }:
                json.WriteNumberValue(number);
                break;
            case ScalarValue { Value: double number }:
                json.WriteNumberValue(Math.Round(number, 1));
                break;
            case ScalarValue scalar:
                json.WriteStringValue(Convert.ToString(scalar.Value, CultureInfo.InvariantCulture));
                break;
            case DictionaryValue dictionary:
                json.WriteStartObject();
                foreach (var (name, entry) in dictionary.Elements)
                {
                    json.WritePropertyName(Convert.ToString(name.Value, CultureInfo.InvariantCulture)!);
                    WriteValue(json, entry);
                }

                json.WriteEndObject();
                break;
            default:
                throw new NotSupportedException($"A field of the type {value.GetType().Name} is not expected in the system log.");
        }
    }

    private static void WriteFailure(Utf8JsonWriter json, Exception? failure)
    {
        if (failure is null)
        {
            return;
        }

        json.WriteStartArray("failure");
        for (; failure is not null; failure = failure.InnerException)
        {
            json.WriteStartObject();
            json.WriteString("type", failure.GetType().FullName);
            if (failure is PostgresException { SqlState: var sqlState })
            {
                json.WriteString("sqlState", sqlState);
            }

            json.WriteString("stack", failure.StackTrace);
            json.WriteEndObject();
        }

        json.WriteEndArray();
    }
}
