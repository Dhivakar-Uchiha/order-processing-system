using System.Globalization;

namespace OrderProcessing.Platform;

/// <summary>A page of a list with the total number of entries.</summary>
public sealed record PageView<T>(IReadOnlyList<T> Items, long Page, int PageSize, int Total);

/// <summary>Writes every answer of the application in one form.</summary>
public static class Answers
{
    public const string ReferenceNumberHeader = "X-Reference-Number";

    public static IResult Json<T>(T value, int status = StatusCodes.Status200OK) =>
        Results.Json(value, ApiJson.Options, statusCode: status);

    public static IResult From<T>(Result<T> result, int status = StatusCodes.Status200OK)
        where T : notnull =>
        result.Refusal is { } refusal ? Refused(refusal) : Json(result.Value, status);

    public static IResult Refused(Refusal refusal) => new RefusalResult(refusal);

    /// <summary>Problem Details (RFC 9457) with the code and the reference number.</summary>
    public static Task WriteRefusalAsync(HttpContext context, Refusal refusal)
    {
        var body = new Dictionary<string, object>
        {
            ["type"] = "about:blank",
            ["title"] = refusal.Message,
            ["status"] = refusal.Status,
            ["code"] = refusal.Code,
            ["referenceNumber"] = context.RequestServices.GetRequiredService<RequestInfo>().ReferenceNumber,
        };
        foreach (var (name, value) in refusal.Details)
        {
            body[name] = value;
        }

        if (refusal.RetryAfter is { } wait)
        {
            var seconds = Math.Max(1, (long)Math.Ceiling(wait.TotalSeconds));
            context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        }

        if (refusal.Status == StatusCodes.Status401Unauthorized)
        {
            context.Response.Headers.WWWAuthenticate = "Bearer";
        }

        context.Response.StatusCode = refusal.Status;
        return context.Response.WriteAsJsonAsync(
            body, ApiJson.Options, "application/problem+json", CancellationToken.None);
    }

    private sealed class RefusalResult(Refusal refusal) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => WriteRefusalAsync(httpContext, refusal);
    }
}
