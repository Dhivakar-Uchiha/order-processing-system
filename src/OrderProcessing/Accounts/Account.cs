using System.Text.RegularExpressions;

namespace OrderProcessing.Accounts;

/// <summary>An account. There is no method and no statement that changes a role (SEC-016).</summary>
public sealed class Account
{
    public const string AdminRole = "Admin";
    public const string CustomerRole = "Customer";

    public required Guid Id { get; init; }
    public required string UserName { get; init; }

    /// <summary>The name in small letters. It is unique, so Sample.User and sample.user are one person.</summary>
    public required string UserNameKey { get; init; }
    public required string PasswordHash { get; init; }
    public required string Role { get; init; }
    public required DateTime CreatedAt { get; init; }
}

/// <summary>An open session. The number itself is only in the token, the database holds its hash.</summary>
public sealed class Session
{
    public required byte[] NumberHash { get; init; }
    public required Guid AccountId { get; init; }
    public required DateTime CreatedAt { get; init; }
    public required DateTime LastRequestAt { get; init; }
}

public static partial class UserNames
{
    /// <summary>The reserved name of the first Admin (SEC-013).</summary>
    public const string Admin = "admin";

    public const int Shortest = 3;
    public const int Longest = 50;
    public const string Characters = "^[A-Za-z0-9._-]+$";
    public const string Rule = "3 to 50 characters: letters A to Z, digits, dot, hyphen and underscore";

    public static bool IsAllowed(string name) => Pattern().IsMatch(name);

    public static string KeyOf(string name) => name.ToLowerInvariant();

    // \z and not $, because $ also matches before a line end at the end of the text.
    [GeneratedRegex(@"\A[A-Za-z0-9._-]{3,50}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
