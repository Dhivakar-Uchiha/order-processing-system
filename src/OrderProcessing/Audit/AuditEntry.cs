namespace OrderProcessing.Audit;

/// <summary>Who changed or tried what, and when (SEC-006). Never holds a password, a token or a typed user name.</summary>
public sealed class AuditEntry
{
    public long Id { get; private set; }
    public required DateTime At { get; init; }
    public required string Kind { get; init; }
    public required string Actor { get; init; }
    public required string ReferenceNumber { get; init; }
    public Guid? AccountId { get; init; }
    public Guid? OrderId { get; init; }
    public Guid? ProductId { get; init; }
    public string? OldStatus { get; init; }
    public string? NewStatus { get; init; }
    public decimal? OldPrice { get; init; }
    public decimal? NewPrice { get; init; }
}

public static class AuditActors
{
    public const string Account = "account";
    public const string Job = "job";
    public const string System = "system";
    public const string Unknown = "unknown";

    public static readonly IReadOnlyList<string> All = [Account, Job, System, Unknown];
}

public static class AuditKinds
{
    public const string OrderStatusChanged = "order_status_changed";
    public const string ProductCreated = "product_created";
    public const string ProductPriceChanged = "product_price_changed";
    public const string ProductDeactivated = "product_deactivated";
    public const string ProductReactivated = "product_reactivated";
    public const string SignedUp = "signed_up";
    public const string SignedIn = "signed_in";
    public const string SignInRefused = "sign_in_refused";
    public const string SignInLimitBegan = "sign_in_limit_began";
    public const string RequestLimitReached = "request_limit_reached";
    public const string AccessRefused = "access_refused";
    public const string AdminCreated = "admin_created";

    public static readonly IReadOnlyList<string> All =
    [
        OrderStatusChanged, ProductCreated, ProductPriceChanged, ProductDeactivated, ProductReactivated, SignedUp,
        SignedIn, SignInRefused, SignInLimitBegan, RequestLimitReached, AccessRefused, AdminCreated,
    ];
}
