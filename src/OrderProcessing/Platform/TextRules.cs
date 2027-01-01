namespace OrderProcessing.Platform;

public static class TextRules
{
    /// <summary>The length in characters as people and PostgreSQL count them, and not in UTF-16 units.</summary>
    public static int Length(string text) => text.EnumerateRunes().Count();

    /// <summary>PostgreSQL cannot hold the character U+0000 in a text.</summary>
    public static bool CanBeStored(string text) => !text.Contains('\0');
}
