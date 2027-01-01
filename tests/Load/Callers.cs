using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace OrderProcessing.Tests.Load;

/// <summary>19 customers and one Admin who work at the same time, each one waiting for the answer before the next request.</summary>
public sealed class Callers(Uri address)
{
    public const int Customers = 19;
    private static readonly TimeSpan ShortestStep = TimeSpan.FromSeconds(1.0 / 150);

    private readonly ConcurrentDictionary<string, ConcurrentBag<double>> _times = new();
    private readonly ConcurrentDictionary<string, int> _unexpected = new();
    private volatile bool _measures;

    /// <summary>Milliseconds of each request, by operation.</summary>
    public IReadOnlyDictionary<string, double[]> Times =>
        _times.ToDictionary(pair => pair.Key, pair => pair.Value.Order().ToArray());

    /// <summary>Answers that nobody expects, with their number, also those while warming up.</summary>
    public IReadOnlyDictionary<string, int> Unexpected => _unexpected;

    public async Task RunAsync(TimeSpan warmUp, TimeSpan measured, CancellationToken stop)
    {
        using var end = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var work = Enumerable.Range(1, Customers).Select(number => CustomerAsync(number, end.Token)).Append(AdminAsync(end.Token)).ToArray();
        var all = Task.WhenAll(work);
        await Task.WhenAny(all, Task.Delay(warmUp, stop));
        _measures = true;
        await Task.WhenAny(all, Task.Delay(measured, stop));
        _measures = false;
        await end.CancelAsync();
        await all;
        stop.ThrowIfCancellationRequested();
    }

    private async Task CustomerAsync(int number, CancellationToken end)
    {
        using var http = await SignInAsync($"customer.{number * 50}");
        var products = (await http.GetFromJsonAsync<JsonElement>("/api/products?pageSize=50", CancellationToken.None))
            .GetProperty("items").EnumerateArray()
            .Select(product => (Id: product.GetProperty("id").GetGuid(), Price: product.GetProperty("price").GetDecimal())).ToArray();
        for (var turn = number; !end.IsCancellationRequested; turn++)
        {
            var (first, second) = (products[turn % products.Length], products[(turn + 7) % products.Length]);
            var order = new
            {
                lines = new[]
                {
                    new { productId = first.Id, quantity = 1, expectedPrice = first.Price },
                    new { productId = second.Id, quantity = 2, expectedPrice = second.Price },
                },
            };
            var created = await SendAsync(http, "create", HttpMethod.Post, "/api/orders", order, HttpStatusCode.Created);
            if (created is not { } answer)
            {
                continue;
            }

            var id = answer.GetProperty("id").GetGuid();
            await SendAsync(http, "read", HttpMethod.Get, $"/api/orders/{id}", null, HttpStatusCode.OK);
            await SendAsync(http, "list", HttpMethod.Get, "/api/orders", null, HttpStatusCode.OK);
            await SendAsync(http, "cancel", HttpMethod.Post, $"/api/orders/{id}/cancel", null, HttpStatusCode.OK);
        }
    }

    private async Task AdminAsync(CancellationToken end)
    {
        using var http = await SignInAsync("admin");
        string[] statuses = ["PENDING", "PROCESSING", "SHIPPED", "DELIVERED", "CANCELLED"];
        for (var turn = 0; !end.IsCancellationRequested; turn++)
        {
            await SendAsync(http, "list (Admin, all)", HttpMethod.Get, "/api/orders", null, HttpStatusCode.OK);
            await SendAsync(
                http, "list (Admin, filter)", HttpMethod.Get, $"/api/orders?status={statuses[turn % statuses.Length]}", null, HttpStatusCode.OK);
        }
    }

    private async Task<JsonElement?> SendAsync(
        HttpClient http, string operation, HttpMethod method, string path, object? body, HttpStatusCode expected)
    {
        var start = Stopwatch.GetTimestamp();
        var counts = _measures;
        try
        {
            using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
            using var response = await http.SendAsync(request);
            var answer = await response.Content.ReadFromJsonAsync<JsonElement>();
            var time = Stopwatch.GetElapsedTime(start);
            if (response.StatusCode != expected)
            {
                _unexpected.AddOrUpdate($"{operation}: {(int)response.StatusCode}", 1, (_, count) => count + 1);
                return null;
            }

            if (counts)
            {
                _times.GetOrAdd(operation, _ => []).Add(time.TotalMilliseconds);
            }

            return answer;
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or JsonException)
        {
            _unexpected.AddOrUpdate($"{operation}: {failure.GetType().Name}", 1, (_, count) => count + 1);
            return null;
        }
        finally
        {
            var rest = ShortestStep - Stopwatch.GetElapsedTime(start);
            if (rest > TimeSpan.Zero)
            {
                await Task.Delay(rest);
            }
        }
    }

    private async Task<HttpClient> SignInAsync(string userName)
    {
        var http = new HttpClient { BaseAddress = address };
        using var response = await http.PostAsJsonAsync("/api/sessions", new { userName, password = LoadDatabase.Password });
        response.EnsureSuccessStatusCode();
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", answer.GetProperty("accessToken").GetString());
        return http;
    }
}
