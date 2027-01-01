using System.Net.Sockets;
using System.Text;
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

        return $"the preparation of the database failed ({Cause(failure)}).{Places(failure)}";
    }

    /// <summary>Where it happened, without the messages, because those can repeat a secret or a stored value (SEC-017).</summary>
    private static string Places(Exception failure)
    {
        var text = new StringBuilder();
        for (var part = failure; part is not null; part = part.InnerException)
        {
            text.AppendLine().Append(part.GetType().FullName).AppendLine().Append(part.StackTrace);
        }

        return text.ToString();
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
