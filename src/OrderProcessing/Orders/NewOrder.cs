using System.Globalization;
using Microsoft.Extensions.Primitives;
using OrderProcessing.Platform;

namespace OrderProcessing.Orders;

/// <summary>A line of a request that has passed the checks of its form.</summary>
public sealed record NewOrderLine(Guid ProductId, int Quantity, decimal ExpectedPrice);

/// <summary>
/// Reads the form of an order. Only rules that are fixed in the code stand here. A saved order always met them, so they
/// never refuse a repeated request (BR-021).
/// </summary>
public static class NewOrder
{
    public const int LongestRequestKey = 100;
    public const string RequestKeyHeader = "Idempotency-Key";

    public sealed record LineBody(Guid? ProductId, int? Quantity, decimal? ExpectedPrice);

    public sealed record Body(List<LineBody?>? Lines);

    public static string? ReadRequestKey(StringValues header, ICollection<FieldError> errors)
    {
        if (header.Count == 0)
        {
            return null;
        }

        if (header is [{ } key] && TextRules.Length(key) is >= 1 and <= LongestRequestKey)
        {
            return key;
        }

        errors.Add(new FieldError(RequestKeyHeader, $"1 to {LongestRequestKey} characters, sent once"));
        return null;
    }

    public static IReadOnlyList<NewOrderLine> ReadLines(Body body, AppSettings settings, ICollection<FieldError> errors)
    {
        if (body.Lines is not { Count: > 0 } sent)
        {
            errors.Add(new FieldError("lines", body.Lines is null ? "is missing" : "at least one line"));
            return [];
        }

        // More lines than any setting allows. They are not looked at one by one: 256 KB hold so many empty lines that their
        // errors would need a multiple of the memory.
        if (sent.Count > AppSettings.HighestMaxOrderLines)
        {
            errors.Add(new FieldError("lines", LinesRule(settings.MaxOrderLines)));
            return [];
        }

        var lines = new List<NewOrderLine>(sent.Count);
        var productIds = new HashSet<Guid>();
        for (var index = 0; index < sent.Count; index++)
        {
            var field = string.Create(CultureInfo.InvariantCulture, $"lines[{index}]");
            if (sent[index] is not { } line)
            {
                errors.Add(new FieldError(field, "is missing"));
                continue;
            }

            if (line.ProductId is not { } productId)
            {
                errors.Add(new FieldError($"{field}.productId", "is missing"));
            }
            else if (!productIds.Add(productId))
            {
                errors.Add(new FieldError($"{field}.productId", "each product in one line only"));
            }

            if (line.Quantity is null)
            {
                errors.Add(new FieldError($"{field}.quantity", "is missing"));
            }
            else if (line.Quantity < 1)
            {
                errors.Add(new FieldError($"{field}.quantity", QuantityRule(settings.MaxLineQuantity)));
            }

            if (line.ExpectedPrice is not { } price)
            {
                errors.Add(new FieldError($"{field}.expectedPrice", "is missing"));
            }
            else if (!Prices.IsAllowed(price))
            {
                errors.Add(new FieldError($"{field}.expectedPrice", Prices.Rule));
            }

            if (errors.Count == 0)
            {
                lines.Add(new NewOrderLine(line.ProductId!.Value, line.Quantity!.Value, line.ExpectedPrice!.Value));
            }
        }

        return lines;
    }

    public static string LinesRule(int maxOrderLines) => string.Create(CultureInfo.InvariantCulture, $"1 to {maxOrderLines} lines");

    public static string QuantityRule(int maxLineQuantity) =>
        string.Create(CultureInfo.InvariantCulture, $"whole number from 1 to {maxLineQuantity}");
}
