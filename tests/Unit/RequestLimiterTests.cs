using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using OrderProcessing.Accounts;
using OrderProcessing.Platform;

namespace OrderProcessing.Tests.Unit;

/// <summary>A request counts in the minute in which it came in, also if its session is checked only after the end (SEC-008).</summary>
public sealed class RequestLimiterTests : IDisposable
{
    private static readonly Guid Account = Guid.NewGuid();

    private readonly FakeTimeProvider _clock = new();
    private readonly RequestLimiter _limiter;

    public RequestLimiterTests() => _limiter = new RequestLimiter(_clock, AppSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?>
        {
            ["CurrencyCode"] = "INR",
            ["ConnectionStrings:Database"] = "Host=nowhere",
            ["RequestsPerMinute"] = "2",
        }).Build()).Settings!);

    public void Dispose() => _limiter.Dispose();

    [Fact]
    public void A_late_check_does_not_use_up_a_place_of_the_next_minute()
    {
        _limiter.Confirm(Enter());
        var late = GoTo(59, Enter);
        GoTo(61, () => _limiter.Confirm(late));

        _limiter.Confirm(Enter());
        _limiter.Confirm(Enter());

        Assert.Equal(TimeSpan.FromSeconds(60), _limiter.TryEnter(Account).Wait);
    }

    [Fact]
    public void A_late_check_does_not_count_after_the_next_minute_has_begun()
    {
        _limiter.Confirm(Enter());
        var late = GoTo(59, Enter);
        GoTo(61, () => _limiter.Confirm(Enter()));
        _limiter.Confirm(late);

        _limiter.Confirm(Enter());

        Assert.Equal(TimeSpan.FromSeconds(60), _limiter.TryEnter(Account).Wait);
    }

    [Fact]
    public void A_failed_late_check_leaves_no_trace_and_the_minute_keeps_its_limit()
    {
        _limiter.Confirm(Enter());
        var late = GoTo(59, Enter);
        Assert.Null(_limiter.TryEnter(Account).Place);
        GoTo(61, () => _limiter.GiveBack(late));

        _limiter.Confirm(Enter());
        _limiter.Confirm(Enter());

        Assert.Null(_limiter.TryEnter(Account).Place);
    }

    private RequestLimiter.Place Enter() =>
        _limiter.TryEnter(Account).Place ?? throw new InvalidOperationException("The limiter gave no place.");

    private T GoTo<T>(int second, Func<T> action)
    {
        MoveTo(second);
        return action();
    }

    private void GoTo(int second, Action action)
    {
        MoveTo(second);
        action();
    }

    private void MoveTo(int second) => _clock.Advance(_clock.Start.AddSeconds(second) - _clock.GetUtcNow());
}
