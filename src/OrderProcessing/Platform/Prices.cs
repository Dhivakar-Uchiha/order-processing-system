namespace OrderProcessing.Platform;

/// <summary>The rule for every price that a caller sends (BR-009).</summary>
public static class Prices
{
    public const decimal Lowest = 0.01m;
    public const decimal Highest = 99_999.99m;
    public const string Rule = "number from 0.01 to 99999.99 with at most two decimals";

    public static bool IsAllowed(decimal price) => price is >= Lowest and <= Highest && decimal.Round(price, 2) == price;
}
