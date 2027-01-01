namespace OrderProcessing.Platform;

/// <summary>What the pipeline knows about the current request. One for each request.</summary>
public sealed class RequestInfo
{
    public string ReferenceNumber { get; } = NewReferenceNumber();

    /// <summary>The account of the session, or null as long as nobody is signed in.</summary>
    public Guid? AccountId { get; private set; }

    /// <summary>The stored role, never one that the caller sent (SEC-016).</summary>
    public string? Role { get; private set; }

    /// <summary>True if the role sees the records of everybody, and deactivated products too.</summary>
    public bool SeesAllRecords { get; private set; }

    /// <summary>The filter for records that belong to an account. Null means: no filter.</summary>
    public Guid? OwnerFilter => SeesAllRecords ? null : SignedInAccountId;

    public Guid SignedInAccountId =>
        AccountId ?? throw new InvalidOperationException("This function was reached without a session.");

    public void SignIn(Guid accountId, string role, bool seesAllRecords)
    {
        AccountId = accountId;
        Role = role;
        SeesAllRecords = seesAllRecords;
    }

    public static string NewReferenceNumber() => Guid.NewGuid().ToString("N");
}
