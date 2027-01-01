using System.Net.Sockets;
using Npgsql;
using OrderProcessing.Platform.Database;

namespace OrderProcessing.Start;

/// <summary>Explains a failed start to the person in front of the console, without a secret and without a stored value.</summary>
public static class StartFailures
{
    public static string Describe(Exception failure)
    {
        if (failure is StartRefusedException refused)
        {
            return refused.Message;
        }

        if (DatabaseFailures.Find<DatabaseNotAvailableException>(failure) is not null)
        {
            return $"the database cannot be reached ({Cause(failure)}). Check ConnectionStrings__Database and whether PostgreSQL runs.";
        }

        return $"the preparation of the database failed ({Cause(failure)}).";
    }

    private static string Cause(Exception failure)
    {
        if (DatabaseFailures.Find<PostgresException>(failure) is { } answer)
        {
            return $"PostgreSQL answered with the code {answer.SqlState}";
        }

        return DatabaseFailures.Find<SocketException>(failure) is { } socket
            ? $"network: {socket.SocketErrorCode}"
            : failure.GetBaseException().GetType().Name;
    }
}
