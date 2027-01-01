using Microsoft.Extensions.Configuration;
using OrderProcessing.Platform;

namespace OrderProcessing.Tests.Unit;

public sealed class SettingsTests
{
    /// <summary>Copied by hand from the table "Settings" of the requirements. The partner lets a limit of a pair stand alone.</summary>
    public static TheoryData<string, int, int, int, string, string, string> WholeNumbers => new()
    {
        { "JobIntervalSeconds", 300, 1, 3_600, "", "", "" },
        { "MinimumOrderAgeSeconds", 0, 0, 86_400, "", "", "" },
        { "MaxOrderLines", 100, 1, 500, "", "", "" },
        { "MaxLineQuantity", 1_000, 1, 100_000, "", "", "" },
        { "DefaultPageSize", 20, 1, 500, "MaxPageSize", "500", "500" },
        { "MaxPageSize", 100, 1, 500, "DefaultPageSize", "1", "1" },
        { "SessionIdleSeconds", 300, 10, 3_600, "SessionMaxSeconds", "3600", "3600" },
        { "SessionMaxSeconds", 3_600, 60, 28_800, "SessionIdleSeconds", "60", "60" },
        { "RequestsPerMinute", 120, 1, 10_000, "", "", "" },
        { "SignInFailuresPerUserName", 5, 1, 100, "", "", "" },
        { "SignInFailuresPerSource", 20, 1, 100, "", "", "" },
        { "SignInsPerUserName", 10, 1, 100, "", "", "" },
        { "SignUpsPerSource", 10, 1, 100, "", "", "" },
        { "LogRetentionDays", 30, 1, 365, "", "", "" },
    };

    [Theory]
    [MemberData(nameof(WholeNumbers))]
    public void TC_044_Every_setting_limits(
        string name, int defaultValue, int lowest, int highest, string partner, string partnerAtLowest, string partnerAtHighest)
    {
        Assert.Equal(lowest, Accepted(name, lowest.ToString(), partner, partnerAtLowest));
        Assert.Equal(highest, Accepted(name, highest.ToString(), partner, partnerAtHighest));
        Assert.Equal(defaultValue, Accepted(name, "", "", ""));
        Assert.Equal(defaultValue, Accepted(name, null, "", ""));

        foreach (var wrong in new[] { (lowest - 1).ToString(), (highest + 1).ToString(), "1.5", "-1", "abc" })
        {
            var (settings, problems) = Read((name, wrong));
            Assert.Null(settings);
            var problem = Assert.Single(problems);
            Assert.StartsWith(name + ":", problem, StringComparison.Ordinal);
            Assert.Contains($"from {lowest} to {highest}", problem, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TC_044_Every_setting_pairs_and_all_problems_at_once()
    {
        foreach (var (lower, lowerValue, upper, upperValue) in new[]
        {
            ("DefaultPageSize", "50", "MaxPageSize", "20"), ("SessionIdleSeconds", "3600", "SessionMaxSeconds", "1800"),
        })
        {
            var (settings, problems) = Read((lower, lowerValue), (upper, upperValue));
            Assert.Null(settings);
            var problem = Assert.Single(problems);
            Assert.Contains(lower, problem, StringComparison.Ordinal);
            Assert.Contains(upper, problem, StringComparison.Ordinal);
            Assert.NotNull(Read((lower, upperValue), (upper, upperValue)).Settings);
        }

        var wrong = WholeNumbers.Select(row => row.Data.Item1).ToList();
        var all = Read([.. wrong.Select(name => (name, (string?)"abc")), ("CurrencyCode", null), ("AdminPassword", "short"), ("ConnectionStrings:Database", null)]);
        Assert.Null(all.Settings);
        Assert.Equal(17, all.Problems.Count);
        Assert.All([.. wrong, "CurrencyCode", "AdminPassword", "ConnectionStrings__Database"], name =>
            Assert.Single(all.Problems, problem => problem.StartsWith(name + ":", StringComparison.Ordinal)));
    }

    private static int Accepted(string name, string? value, string partner, string partnerValue)
    {
        var (settings, problems) = partner.Length == 0 ? Read((name, value)) : Read((name, value), (partner, partnerValue));
        Assert.Empty(problems);
        return (int)typeof(AppSettings).GetProperty(name)!.GetValue(settings)!;
    }

    private static (AppSettings? Settings, IReadOnlyList<string> Problems) Read(params (string Name, string? Value)[] given)
    {
        var values = new Dictionary<string, string?> { ["CurrencyCode"] = "INR", ["ConnectionStrings:Database"] = "Host=localhost" };
        foreach (var (name, value) in given)
        {
            if (value is null)
            {
                values.Remove(name);
            }
            else
            {
                values[name] = value;
            }
        }

        return AppSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
    }
}
