using System.Globalization;
using Npgsql;

namespace OrderProcessing.Platform;

/// <summary>All settings of the application, read and checked once at the start (BR-020, BR-021).</summary>
public sealed record AppSettings
{
    public const int PasswordMinLength = 12;
    public const int PasswordMaxLength = 128;

    /// <summary>The highest value that MaxOrderLines can have. No saved order has more lines.</summary>
    public const int HighestMaxOrderLines = 500;

    public required int JobIntervalSeconds { get; init; }
    public required int MinimumOrderAgeSeconds { get; init; }
    public required string CurrencyCode { get; init; }
    public required int MaxOrderLines { get; init; }
    public required int MaxLineQuantity { get; init; }
    public required int DefaultPageSize { get; init; }
    public required int MaxPageSize { get; init; }
    public required int SessionIdleSeconds { get; init; }
    public required int SessionMaxSeconds { get; init; }
    public required int RequestsPerMinute { get; init; }
    public required int SignInFailuresPerUserName { get; init; }
    public required int SignInFailuresPerSource { get; init; }
    public required int SignInsPerUserName { get; init; }
    public required int SignUpsPerSource { get; init; }
    public required int LogRetentionDays { get; init; }
    public required string LogFolder { get; init; }

    /// <summary>A secret. Null if the setting is missing: then no Admin is created (SEC-013).</summary>
    public required string? AdminPassword { get; init; }

    /// <summary>A secret, because it holds the password of the database.</summary>
    public required string DatabaseConnection { get; init; }

    /// <summary>Gives the settings, or every problem that was found. A problem never repeats the value of a secret.</summary>
    public static (AppSettings? Settings, IReadOnlyList<string> Problems) Read(IConfiguration configuration)
    {
        var problems = new List<string>();

        int Number(string name, int defaultValue, int lowest, int highest)
        {
            var text = configuration[name];
            if (string.IsNullOrEmpty(text))
            {
                return defaultValue;
            }

            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                && value >= lowest && value <= highest)
            {
                return value;
            }

            problems.Add(string.Create(CultureInfo.InvariantCulture,
                $"{name}: a whole number from {lowest} to {highest} is allowed."));
            return defaultValue;
        }

        // A pair is only compared if both values are allowed on their own.
        void NotAbove(string lowerName, int lower, string upperName, int upper, int problemsBefore)
        {
            if (problems.Count == problemsBefore && lower > upper)
            {
                problems.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{lowerName} ({lower}) must not be above {upperName} ({upper})."));
            }
        }

        var jobInterval = Number("JobIntervalSeconds", 300, 1, 3_600);
        var minimumOrderAge = Number("MinimumOrderAgeSeconds", 0, 0, 86_400);
        var maxOrderLines = Number("MaxOrderLines", 100, 1, HighestMaxOrderLines);
        var maxLineQuantity = Number("MaxLineQuantity", 1_000, 1, 100_000);

        var problemsBeforePair = problems.Count;
        var defaultPageSize = Number("DefaultPageSize", 20, 1, 500);
        var maxPageSize = Number("MaxPageSize", 100, 1, 500);
        NotAbove("DefaultPageSize", defaultPageSize, "MaxPageSize", maxPageSize, problemsBeforePair);

        problemsBeforePair = problems.Count;
        var sessionIdle = Number("SessionIdleSeconds", 300, 10, 3_600);
        var sessionMax = Number("SessionMaxSeconds", 3_600, 60, 28_800);
        NotAbove("SessionIdleSeconds", sessionIdle, "SessionMaxSeconds", sessionMax, problemsBeforePair);

        var requestsPerMinute = Number("RequestsPerMinute", 120, 1, 10_000);
        var failuresPerUserName = Number("SignInFailuresPerUserName", 5, 1, 100);
        var failuresPerSource = Number("SignInFailuresPerSource", 20, 1, 100);
        var signInsPerUserName = Number("SignInsPerUserName", 10, 1, 100);
        var signUpsPerSource = Number("SignUpsPerSource", 10, 1, 100);
        var logRetention = Number("LogRetentionDays", 30, 1, 365);

        var settings = new AppSettings
        {
            JobIntervalSeconds = jobInterval,
            MinimumOrderAgeSeconds = minimumOrderAge,
            CurrencyCode = ReadCurrency(configuration, problems),
            MaxOrderLines = maxOrderLines,
            MaxLineQuantity = maxLineQuantity,
            DefaultPageSize = defaultPageSize,
            MaxPageSize = maxPageSize,
            SessionIdleSeconds = sessionIdle,
            SessionMaxSeconds = sessionMax,
            RequestsPerMinute = requestsPerMinute,
            SignInFailuresPerUserName = failuresPerUserName,
            SignInFailuresPerSource = failuresPerSource,
            SignInsPerUserName = signInsPerUserName,
            SignUpsPerSource = signUpsPerSource,
            LogRetentionDays = logRetention,
            LogFolder = configuration["LogFolder"] is { Length: > 0 } folder ? folder : "logs",
            AdminPassword = ReadAdminPassword(configuration, problems),
            DatabaseConnection = ReadDatabaseConnection(configuration, problems),
        };

        return problems.Count == 0 ? (settings, problems) : (null, problems);
    }

    /// <summary>The settings that may be shown in the system log: everything except the secrets.</summary>
    public IReadOnlyDictionary<string, object> WithoutSecrets() => new Dictionary<string, object>
    {
        [nameof(JobIntervalSeconds)] = JobIntervalSeconds,
        [nameof(MinimumOrderAgeSeconds)] = MinimumOrderAgeSeconds,
        [nameof(CurrencyCode)] = CurrencyCode,
        [nameof(MaxOrderLines)] = MaxOrderLines,
        [nameof(MaxLineQuantity)] = MaxLineQuantity,
        [nameof(DefaultPageSize)] = DefaultPageSize,
        [nameof(MaxPageSize)] = MaxPageSize,
        [nameof(SessionIdleSeconds)] = SessionIdleSeconds,
        [nameof(SessionMaxSeconds)] = SessionMaxSeconds,
        [nameof(RequestsPerMinute)] = RequestsPerMinute,
        [nameof(SignInFailuresPerUserName)] = SignInFailuresPerUserName,
        [nameof(SignInFailuresPerSource)] = SignInFailuresPerSource,
        [nameof(SignInsPerUserName)] = SignInsPerUserName,
        [nameof(SignUpsPerSource)] = SignUpsPerSource,
        [nameof(LogRetentionDays)] = LogRetentionDays,
    };

    /// <summary>A record prints all its values by default. This one holds secrets, so it prints none.</summary>
    public override string ToString() => nameof(AppSettings);

    private static string ReadCurrency(IConfiguration configuration, List<string> problems)
    {
        var code = configuration["CurrencyCode"];
        if (string.IsNullOrEmpty(code))
        {
            problems.Add("CurrencyCode: is missing and has no default. Set a currency with two decimals, for example INR or SGD.");
            return "";
        }

        if (!Currencies.IsAllowed(code))
        {
            problems.Add("CurrencyCode: three capital letters of a currency with two decimals are allowed, for example INR or SGD.");
        }

        return code;
    }

    private static string? ReadAdminPassword(IConfiguration configuration, List<string> problems)
    {
        var password = configuration["AdminPassword"];
        if (string.IsNullOrEmpty(password))
        {
            return null;
        }

        if (!IsPasswordLengthAllowed(password))
        {
            problems.Add($"AdminPassword: {PasswordMinLength} to {PasswordMaxLength} characters are allowed.");
        }

        return password;
    }

    public static bool IsPasswordLengthAllowed(string password) =>
        TextRules.Length(password) is >= PasswordMinLength and <= PasswordMaxLength;

    private static string ReadDatabaseConnection(IConfiguration configuration, List<string> problems)
    {
        const string Name = "ConnectionStrings__Database";
        var text = configuration.GetConnectionString("Database");
        if (string.IsNullOrEmpty(text))
        {
            problems.Add($"{Name}: is missing. Set the address, the account and the password of the PostgreSQL database.");
            return "";
        }

        try
        {
            if (string.IsNullOrEmpty(new NpgsqlConnectionStringBuilder(text).Host))
            {
                problems.Add($"{Name}: names no Host.");
            }
        }
        catch (Exception failure) when (failure is ArgumentException or FormatException)
        {
            // The text of this failure can repeat a part of the connection string, so it is not shown.
            problems.Add($"{Name}: cannot be read as a connection string of PostgreSQL.");
        }

        return text;
    }
}
