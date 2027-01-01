using System.Net;
using System.Text.Json;

namespace OrderProcessing.Tests.Integration.Support;

/// <summary>An answer of the application. Reading it already checks what every answer must have.</summary>
public sealed class Answer
{
    private static readonly string[] RefusalFields = ["type", "title", "status", "code", "referenceNumber"];
    private static readonly string[] RefusalDetails = ["errors", "products", "currentStatus"];

    private Answer(HttpResponseMessage response, string text)
    {
        Response = response;
        Text = text;
        Json = JsonDocument.Parse(text).RootElement.Clone();
    }

    public HttpResponseMessage Response { get; }
    public string Text { get; }
    public JsonElement Json { get; }
    public int Status => (int)Response.StatusCode;
    public string ReferenceNumber => Response.Headers.GetValues("X-Reference-Number").Single();
    public string? Code => Json.TryGetProperty("code", out var code) ? code.GetString() : null;
    public Guid Id => Json.GetProperty("id").GetGuid();

    public int? RetryAfter => Response.Headers.RetryAfter?.Delta is { } wait ? (int)wait.TotalSeconds : null;

    public static async Task<Answer> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.Matches("^[0-9a-f]{32}$", Assert.Single(response.Headers.GetValues("X-Reference-Number")));
        var answer = new Answer(response, text);
        if (answer.Status >= 400)
        {
            answer.CheckRefusalForm();
        }
        else
        {
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        }

        return answer;
    }

    public Answer IsOk() => Is(HttpStatusCode.OK);

    public Answer IsCreated() => Is(HttpStatusCode.Created);

    public Answer Is(HttpStatusCode expected)
    {
        Assert.True(Response.StatusCode == expected, $"Expected {(int)expected}, but got {Status}: {Text}");
        return this;
    }

    public Answer IsRefused(int status, string code)
    {
        Assert.True(Status == status && Code == code, $"Expected {status} {code}, but got {Status}: {Text}");
        return this;
    }

    /// <summary>400 invalid_input that names exactly these fields, each with a rule.</summary>
    public Answer IsInvalid(params string[] fields)
    {
        IsRefused(400, "invalid_input");
        Assert.Equal(fields, Json.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("field").GetString()!));
        return this;
    }

    public string RuleOf(string field) => Json.GetProperty("errors").EnumerateArray()
        .Single(error => error.GetProperty("field").GetString() == field).GetProperty("rule").GetString()!;

    /// <summary>The names of the fields, to compare them with the contract.</summary>
    public static string[] FieldsOf(JsonElement json) => [.. json.EnumerateObject().Select(field => field.Name)];

    private void CheckRefusalForm()
    {
        Assert.Equal("application/problem+json", Response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Status, Json.GetProperty("status").GetInt32());
        Assert.Equal("about:blank", Json.GetProperty("type").GetString());
        Assert.Equal(ReferenceNumber, Json.GetProperty("referenceNumber").GetString());
        Assert.NotEmpty(Json.GetProperty("title").GetString()!);
        var fields = FieldsOf(Json);
        Assert.Equal(RefusalFields, fields.Take(RefusalFields.Length));
        Assert.Empty(fields.Skip(RefusalFields.Length).Except(RefusalDetails));
        if (Json.TryGetProperty("errors", out var errors))
        {
            Assert.All(errors.EnumerateArray(), error =>
            {
                Assert.Equal(["field", "rule"], FieldsOf(error));
                Assert.NotEmpty(error.GetProperty("rule").GetString()!);
            });
        }
    }
}
