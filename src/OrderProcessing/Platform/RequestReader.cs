using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;

namespace OrderProcessing.Platform;

/// <summary>A page of a list, counted from 1.</summary>
public readonly record struct PageRequest(long Page, int Size)
{
    /// <summary>
    /// How many entries stand before this page, or null if the page lies behind the end of the list. Compared by
    /// dividing, because page times size could overflow.
    /// </summary>
    public int? OffsetIn(int total) => Page - 1 < (total + (long)Size - 1) / Size ? (int)((Page - 1) * Size) : null;
}

/// <summary>Reads the parts of a request by one rule, so that every wrong value gets the same form of answer.</summary>
public sealed class RequestReader(AppSettings settings)
{
    public const int MaxBodyBytes = 262_144;

    /// <summary>
    /// A body that is too large is read on and thrown away up to this size. If the connection were closed while the
    /// caller still sends, the caller would see a broken connection and not the answer 413.
    /// </summary>
    private const int MaxReadBytes = 8 * MaxBodyBytes;

    private const int PartBytes = 16_384;
    private const int LongestFieldName = 100;
    private static readonly object BodyKey = new();

    /// <summary>An ID that is not a UUID cannot exist, so it is answered like an unknown one.</summary>
    public static Result<Guid> ReadId(string? text) => TryReadId(text, out var id) ? id : Refusal.NotFound;

    /// <summary>The parser of .NET also takes spaces around the ID and signs inside it, so the text is compared too.</summary>
    public static bool TryReadId(string? text, out Guid id) =>
        Guid.TryParseExact(text, "D", out id) && id.ToString("D").Equals(text, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads the body to its end, once for each request, and keeps at most <see cref="MaxBodyBytes"/>. The web server
    /// applies a limit only while somebody reads, and closes the connection at once. So its limit is raised here to
    /// <see cref="MaxReadBytes"/>, and this method refuses what is too large.
    /// </summary>
    public static async Task<Result<byte[]>> ReadWholeBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.HttpContext.Items[BodyKey] is byte[] alreadyRead)
        {
            return alreadyRead;
        }

        if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaxReadBytes;
        }

        try
        {
            using var buffer = new MemoryStream();
            var part = new byte[PartBytes];
            var size = 0;
            int length;
            while ((length = await request.Body.ReadAsync(part, cancellationToken)) > 0)
            {
                size += length;
                if (size <= MaxBodyBytes)
                {
                    buffer.Write(part, 0, length);
                }
            }

            if (size > MaxBodyBytes)
            {
                return Refusal.RequestTooLarge;
            }

            var body = buffer.ToArray();
            request.HttpContext.Items[BodyKey] = body;
            return body;
        }
        catch (BadHttpRequestException failure)
        {
            return failure.StatusCode == StatusCodes.Status413PayloadTooLarge
                ? Refusal.RequestTooLarge
                : Refusal.InvalidInput(new FieldError("body", "complete and readable"));
        }
    }

    public static async Task<Result<T>> ReadBodyAsync<T>(HttpRequest request, CancellationToken cancellationToken)
        where T : class
    {
        var body = await ReadWholeBodyAsync(request, cancellationToken);
        if (body.Refusal is not null)
        {
            return body.Refusal;
        }

        if (!IsJson(request.ContentType))
        {
            return Refusal.UnsupportedMediaType;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(body.Value, ApiJson.Options) is { } value
                ? value
                : Refusal.InvalidInput(new FieldError("body", "is missing"));
        }
        catch (JsonException failure)
        {
            return Refusal.InvalidInput(new FieldError(
                FieldName(failure.Path), failure is WrongTypeException ? failure.Message : "valid JSON with known fields, each of them once"));
        }
    }

    /// <summary>Reads page and page size. Refuses unknown names, so that a typing mistake does not show the whole list.</summary>
    public PageRequest ReadPage(HttpRequest request, ICollection<FieldError> errors, params IReadOnlyList<string> otherNames)
    {
        foreach (var name in request.Query.Keys)
        {
            if (name is not ("page" or "pageSize") && !otherNames.Contains(name))
            {
                errors.Add(new FieldError(Shortened(name), "is not known"));
            }
        }

        var page = ReadNumber(request, "page", 1, long.MaxValue, "whole number from 1", errors);
        var size = ReadNumber(request, "pageSize", settings.DefaultPageSize, settings.MaxPageSize,
            string.Create(CultureInfo.InvariantCulture, $"whole number from 1 to {settings.MaxPageSize}"), errors);
        return new PageRequest(page, (int)size);
    }

    /// <summary>Gives the one value of a name in the query, or null if the name is missing. A name that appears twice is an error.</summary>
    public static string? ReadQueryValue(HttpRequest request, string name, ICollection<FieldError> errors)
    {
        var values = request.Query[name];
        if (values.Count > 1)
        {
            errors.Add(new FieldError(name, "only once"));
            return null;
        }

        return values.Count == 0 ? null : values[0] ?? "";
    }

    private static long ReadNumber(
        HttpRequest request, string name, long defaultValue, long highest, string rule, ICollection<FieldError> errors)
    {
        var text = ReadQueryValue(request, name, errors);
        if (text is null)
        {
            return defaultValue;
        }

        if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            && value >= 1 && value <= highest)
        {
            return value;
        }

        errors.Add(new FieldError(name, rule));
        return defaultValue;
    }

    private static bool IsJson(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var type)
        && string.Equals(type.MediaType, "application/json", StringComparison.OrdinalIgnoreCase)
        && (type.CharSet is null || string.Equals(type.CharSet.Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase));

    /// <summary>Changes the path of the JSON reader, for example $.lines[0].quantity, to the name that the caller knows.</summary>
    private static string FieldName(string? path)
    {
        var name = (path ?? "").TrimStart('$').TrimStart('.');
        return name.Length == 0 ? "body" : Shortened(name);
    }

    private static string Shortened(string name) => name.Length <= LongestFieldName ? name : name[..LongestFieldName];
}
