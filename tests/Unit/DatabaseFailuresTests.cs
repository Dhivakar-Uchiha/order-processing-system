using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using OrderProcessing.Platform.Database;

namespace OrderProcessing.Tests.Unit;

/// <summary>What a failure of the database means for the caller. Most of these failures cannot be forced with a real database.</summary>
public sealed class DatabaseFailuresTests
{
    private const string TimeIsOver = "the time of the command is over";
    private const string Broken = "the connection is broken";
    private const string BrokenSocket = "the socket is broken";
    private const string OtherFailure = "another failure of Npgsql";
    private const string NoConnection = "no connection could be opened";
    private const string CommitUnanswered = "the commit got no answer, because its time is over";
    private const string NotOfTheDatabase = "not a failure of the database";

    [Theory]
    [InlineData("57014", "try_again", 503)] // the statement was cancelled, for example by statement_timeout
    [InlineData("55P03", "try_again", 503)] // lock_timeout
    [InlineData("40P01", "try_again", 503)] // deadlock
    [InlineData("57P01", "database_not_available", 503)] // the database is being stopped
    [InlineData("57P03", "database_not_available", 503)] // the database is starting
    [InlineData("08006", "database_not_available", 503)] // the connection has failed
    [InlineData("08P01", "database_not_available", 503)]
    [InlineData("53300", "database_not_available", 503)] // too many connections
    [InlineData("23505", "unexpected_failure", 500)]
    [InlineData("53100", "unexpected_failure", 500)] // the disk is full
    [InlineData("XX000", "unexpected_failure", 500)]
    [InlineData(TimeIsOver, "try_again", 503)]
    [InlineData(Broken, "database_not_available", 503)]
    [InlineData(BrokenSocket, "database_not_available", 503)]
    [InlineData(OtherFailure, "unexpected_failure", 500)]
    [InlineData(NoConnection, "database_not_available", 503)]
    [InlineData(CommitUnanswered, "database_not_available", 503)]
    [InlineData(NotOfTheDatabase, "unexpected_failure", 500)]
    public void A_failure_has_one_meaning(string failure, string code, int status)
    {
        var exception = ExceptionOf(failure);

        var refusal = DatabaseFailures.ToRefusal(exception);
        // EF Core puts the failure of a saved change into an exception of its own.
        var inside = DatabaseFailures.ToRefusal(new DbUpdateException("Not saved.", exception));

        Assert.Equal((code, status), (refusal.Code, refusal.Status));
        Assert.Equal(refusal, inside);
    }

    private static Exception ExceptionOf(string failure) => failure switch
    {
        TimeIsOver => new NpgsqlException(failure, new TimeoutException()),
        Broken => new NpgsqlException(failure, new IOException()),
        BrokenSocket => new NpgsqlException(failure, new SocketException()),
        OtherFailure => new NpgsqlException(failure),
        NoConnection => new DatabaseNotAvailableException(new NpgsqlException(failure)),
        // Without its own rule this would be "try again", and the caller could send a saved operation a second time.
        CommitUnanswered => new CommitUnansweredException(new NpgsqlException(failure, new TimeoutException())),
        NotOfTheDatabase => new InvalidOperationException(failure),
        _ => new PostgresException("A message of the database.", "ERROR", "ERROR", failure),
    };
}
