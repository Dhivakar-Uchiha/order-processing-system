using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OrderProcessing.Platform;

/// <summary>A value has the wrong type. The message is the rule that it breaks.</summary>
public sealed class WrongTypeException(string rule) : JsonException(rule);

/// <summary>The one way in which this application reads and writes JSON.</summary>
public static class ApiJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        Converters = { new TextConverter(), new WholeNumberConverter(), new UuidConverter(), new MoneyConverter() },
    };

    private sealed class TextConverter : JsonConverter<string>
    {
        public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                throw new WrongTypeException("text");
            }

            try
            {
                return reader.GetString()!;
            }
            catch (InvalidOperationException)
            {
                throw new WrongTypeException("text with valid characters");
            }
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }

    private sealed class WholeNumberConverter : JsonConverter<int>
    {
        public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var value)
                ? value
                : throw new WrongTypeException("whole number");

        public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(value);
    }

    private sealed class UuidConverter : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && reader.TryGetGuid(out var value)
                ? value
                : throw new WrongTypeException("UUID");

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }

    /// <summary>Every decimal number of the interface is an amount of money and is written with exactly two decimals.</summary>
    private sealed class MoneyConverter : JsonConverter<decimal>
    {
        /// <summary>A longer number would be rounded while it is read, so the check of its decimals would come too late.</summary>
        private const int LongestNumber = 28;

        public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Number && reader.ValueSpan.Length <= LongestNumber
                && reader.TryGetDecimal(out var value)
                ? value
                : throw new WrongTypeException("number with at most two decimals");

        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
            writer.WriteRawValue(value.ToString("F2", CultureInfo.InvariantCulture));
    }
}
