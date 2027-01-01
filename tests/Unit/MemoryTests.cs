using System.Collections;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using OrderProcessing.Accounts;
using OrderProcessing.Orders;
using OrderProcessing.Platform;

namespace OrderProcessing.Tests.Unit;

/// <summary>Found by the reviews: what a caller sends must not fill the memory, and cleaning it up must not end a limit.</summary>
public sealed class MemoryTests
{
    private static readonly AppSettings Settings = AppSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["CurrencyCode"] = "INR", ["ConnectionStrings:Database"] = "Host=nowhere" }).Build()).Settings!;

    [Theory]
    [InlineData(500, 1_500)]
    [InlineData(501, 1)]
    [InlineData(87_000, 1)]
    public void Empty_lines_give_a_bounded_number_of_errors(int lines, int expectedErrors)
    {
        var errors = new List<FieldError>();
        var body = new NewOrder.Body([.. Enumerable.Repeat(new NewOrder.LineBody(null, null, null), lines)]);

        Assert.Empty(NewOrder.ReadLines(body, Settings, errors));

        Assert.Equal(expectedErrors, errors.Count);
    }

    [Fact]
    public void A_refused_source_adds_no_user_names()
    {
        using var limiter = new SignInLimiter(TimeProvider.System, Settings);
        for (var n = 0; n < 20; n++)
        {
            Assert.Null(limiter.TryBegin($"name.{n}", "192.0.2.1"));
            limiter.End($"name.{n}", "192.0.2.1", SignInOutcome.Failure);
        }

        for (var n = 20; n < 1_000; n++)
        {
            Assert.NotNull(limiter.TryBegin($"name.{n}", "192.0.2.1"));
        }

        var names = (ICollection)typeof(SignInLimiter).GetField("_names", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(limiter)!;
        Assert.Equal(20, names.Count);
    }

    [Fact]
    public void A_slow_last_check_does_not_shorten_the_limit()
    {
        var clock = new FakeTimeProvider();
        using var limiter = new SignInLimiter(clock, Settings);
        for (var n = 1; n <= 20; n++)
        {
            Assert.Null(limiter.TryBegin($"name.{n}", "192.0.2.1"));
            clock.Advance(n == 20 ? TimeSpan.FromSeconds(70) : TimeSpan.Zero);
            limiter.End($"name.{n}", "192.0.2.1", SignInOutcome.Failure);
        }

        clock.Advance(TimeSpan.FromSeconds(899));
        Assert.Equal(TimeSpan.FromSeconds(1), limiter.TryBegin("another.name", "192.0.2.1"));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(limiter.TryBegin("another.name", "192.0.2.1"));
    }
}
