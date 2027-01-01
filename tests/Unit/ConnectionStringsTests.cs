using Microsoft.Extensions.Configuration;
using Npgsql;
using OrderProcessing.Platform;
using OrderProcessing.Platform.Database;

namespace OrderProcessing.Tests.Unit;

public sealed class ConnectionStringsTests
{
    [Theory]
    [InlineData("Host=localhost", 80)]
    [InlineData("Host=localhost;Maximum Pool Size=7", 7)]
    [InlineData("Host=localhost;maxpoolsize=100", 100)]
    [InlineData("Host=localhost;Minimum Pool Size=90", 90)] // Npgsql refuses a maximum below the minimum
    public void The_pool_of_the_requests_leaves_connections_free_unless_the_setting_names_a_number(string setting, int expected)
    {
        var settings = AppSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CurrencyCode"] = "INR",
            ["ConnectionStrings:Database"] = setting,
        }).Build()).Settings;

        Assert.Equal(expected, new NpgsqlConnectionStringBuilder(new ConnectionStrings(settings!).ForRequests).MaxPoolSize);
    }
}
