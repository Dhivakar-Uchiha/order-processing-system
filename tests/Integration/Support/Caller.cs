using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace OrderProcessing.Tests.Integration.Support;

/// <summary>Somebody who sends requests, with or without a session, from a source that the test chooses.</summary>
public sealed class Caller(HttpClient http, string? token = null, string? source = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string? Token => token;

    public Caller WithToken(string? otherToken) => new(http, otherToken, source);

    public Caller From(string otherSource) => new(http, token, otherSource);

    public Task<Answer> GetAsync(string path) => SendAsync(HttpMethod.Get, path);

    public Task<Answer> PostAsync(string path, object? body = null, params (string Name, string Value)[] headers) =>
        SendAsync(HttpMethod.Post, path, body, headers);

    public Task<Answer> PutAsync(string path, object? body = null) => SendAsync(HttpMethod.Put, path, body);

    public async Task<Answer> SendAsync(
        HttpMethod method, string path, object? body = null, params (string Name, string Value)[] headers) =>
        await Answer.ReadAsync(await SendRawAsync(method, path, ContentOf(body), headers));

    /// <param name="body">A text is sent as it is, anything else as JSON.</param>
    public static HttpContent? ContentOf(object? body) => body switch
    {
        null => null,
        HttpContent content => content,
        string text => new StringContent(text, Encoding.UTF8, "application/json"),
        _ => new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json"),
    };

    public async Task<HttpResponseMessage> SendRawAsync(
        HttpMethod method, string path, HttpContent? content, IEnumerable<(string Name, string Value)>? headers = null,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (source is not null)
        {
            request.Headers.Add(SourceFilter.Header, source);
        }

        foreach (var (name, value) in headers ?? [])
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        return await http.SendAsync(request, cancellationToken);
    }

    // Short forms for the functions that nearly every case needs.

    public Task<Answer> OrderAsync(string? key, params (Guid Product, int Quantity, decimal Price)[] lines) =>
        PostAsync("/api/orders", Order(lines), key is null ? [] : [("Idempotency-Key", key)]);

    public static object Order(params (Guid Product, int Quantity, decimal Price)[] lines) => new
    {
        lines = lines.Select(line => new { productId = line.Product, quantity = line.Quantity, expectedPrice = line.Price }),
    };

    public Task<Answer> ReadOrderAsync(Guid id) => GetAsync($"/api/orders/{id}");

    public Task<Answer> CancelAsync(Guid id) => PostAsync($"/api/orders/{id}/cancel");

    public Task<Answer> SetStatusAsync(Guid id, string status) => PutAsync($"/api/orders/{id}/status", new { status });

    public Task<Answer> SetPriceAsync(Guid id, decimal price) => PutAsync($"/api/products/{id}/price", new { price });

    public Task<Answer> DeactivateAsync(Guid id) => PostAsync($"/api/products/{id}/deactivate");

    public Task<Answer> ReactivateAsync(Guid id) => PostAsync($"/api/products/{id}/reactivate");

    public Task<Answer> SignUpAsync(string userName, string password = TestData.Password) =>
        PostAsync("/api/accounts", new { userName, password });

    public Task<Answer> TrySignInAsync(string userName, string password = TestData.Password) =>
        PostAsync("/api/sessions", new { userName, password });

    public async Task<Caller> SignInAsync(string userName, string password = TestData.Password) =>
        WithToken((await TrySignInAsync(userName, password)).IsOk().Json.GetProperty("accessToken").GetString());

    public static string Text(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);
}
