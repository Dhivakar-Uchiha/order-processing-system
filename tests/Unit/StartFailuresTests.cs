using OrderProcessing.Platform.Database;
using OrderProcessing.Start;

namespace OrderProcessing.Tests.Unit;

public sealed class StartFailuresTests
{
    private const string Secret = "an invented mark";

    [Fact]
    public void An_unexpected_failure_shows_types_and_places_without_messages()
    {
        var text = StartFailures.Describe(Thrown(new InvalidOperationException(Secret, Thrown(new FormatException($"Password={Secret}")))));

        Assert.Contains("System.InvalidOperationException", text, StringComparison.Ordinal);
        Assert.Contains("System.FormatException", text, StringComparison.Ordinal);
        Assert.Equal(2, text.Split($"{nameof(StartFailuresTests)}.{nameof(Thrown)}").Length - 1);
        Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failure_that_is_explained_shows_no_stack()
    {
        Assert.Equal("the reason", StartFailures.Describe(Thrown(new StartRefusedException("the reason"))));
        var text = StartFailures.Describe(Thrown(new DatabaseNotAvailableException(Thrown(new TimeoutException(Secret)))));
        Assert.Contains("the database cannot be reached (TimeoutException)", text, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(Thrown), text, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
    }

    /// <summary>A failure has a stack only after it was thrown.</summary>
    private static Exception Thrown(Exception failure)
    {
        try
        {
            throw failure;
        }
        catch (Exception caught)
        {
            return caught;
        }
    }
}
