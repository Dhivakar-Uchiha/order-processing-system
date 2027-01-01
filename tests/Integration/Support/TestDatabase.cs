using Npgsql;

namespace OrderProcessing.Tests.Integration.Support;

/// <summary>A new database of its own on a real PostgreSQL 18. It is removed at the end.</summary>
public sealed class TestDatabase : IAsyncDisposable
{
    private const string Setting = "ConnectionStrings__TestDatabase";

    private TestDatabase(string name, string connectionString)
    {
        Name = name;
        ConnectionString = connectionString;
    }

    public string Name { get; }

    /// <summary>For the application. Without further options on purpose: the application has to add its own.</summary>
    public string ConnectionString { get; }

    public static async Task<TestDatabase> CreateAsync()
    {
        var server = ServerConnectionString();
        var name = $"test_{Guid.NewGuid():N}";
        await using var connection = new NpgsqlConnection(server);
        try
        {
            await connection.OpenAsync();
        }
        catch (Exception failure)
        {
            throw new InvalidOperationException(
                $"The PostgreSQL server of {Setting} cannot be reached: {failure.GetType().Name}. README.md shows how to start it.");
        }

        Assert.True(connection.PostgreSqlVersion.Major == 18, $"PostgreSQL 18 is needed, but this is {connection.PostgreSqlVersion}.");
        await using var command = new NpgsqlCommand($"CREATE DATABASE {name}", connection);
        await command.ExecuteNonQueryAsync();
        // The application gets a pool, as in production: some failures exist only with connections that are used again.
        return new TestDatabase(name, new NpgsqlConnectionStringBuilder(server) { Database = name, Pooling = true }.ConnectionString);
    }

    public static string ServerConnectionString()
    {
        var text = Environment.GetEnvironmentVariable(Setting);
        Assert.False(string.IsNullOrEmpty(text), $"{Setting} is not set. It names the PostgreSQL 18 server for the tests, see README.md.");
        return new NpgsqlConnectionStringBuilder(text) { Database = "postgres", Pooling = false }.ConnectionString;
    }

    /// <summary>A connection of the test itself, outside every pool.</summary>
    public async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(
            new NpgsqlConnectionStringBuilder(ConnectionString) { Pooling = false, ApplicationName = "test" }.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    public async Task<int> ExecuteAsync(string sql, params object?[] values)
    {
        await using var connection = await OpenAsync();
        await using var command = Command(connection, sql, values);
        return await command.ExecuteNonQueryAsync();
    }

    public async Task<T> ScalarAsync<T>(string sql, params object?[] values)
    {
        await using var connection = await OpenAsync();
        await using var command = Command(connection, sql, values);
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? default! : (T)value;
    }

    /// <summary>All rows, each one as its values by the name of the column. NULL becomes null.</summary>
    public async Task<List<Dictionary<string, object?>>> QueryAsync(string sql, params object?[] values)
    {
        await using var connection = await OpenAsync();
        await using var command = Command(connection, sql, values);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync())
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }

    public Task<long> CountAsync(string table, string where = "true", params object?[] values) =>
        ScalarAsync<long>($"SELECT count(*) FROM {table} WHERE {where}", values);

    /// <summary>Values are used as $1, $2 and so on.</summary>
    public static NpgsqlCommand Command(NpgsqlConnection connection, string sql, params object?[] values)
    {
        var command = new NpgsqlCommand(sql, connection);
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
        }

        return command;
    }

    public async ValueTask DisposeAsync()
    {
        await using var connection = new NpgsqlConnection(ServerConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS {Name} WITH (FORCE)", connection);
        await command.ExecuteNonQueryAsync();
    }
}
