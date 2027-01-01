namespace OrderProcessing.Platform;

/// <summary>One wrong field of a request and the rule that it breaks. Never holds the value that was sent.</summary>
public sealed record FieldError(string Field, string Rule);

/// <summary>A product that is the reason for a refusal. Without a price the price and its currency are left out.</summary>
public sealed record RefusedProduct(Guid ProductId, decimal? CurrentPrice = null, string? Currency = null);

/// <summary>An expected refusal: a normal result and not an exception.</summary>
public sealed record Refusal(string Code, string Message)
{
    public IReadOnlyDictionary<string, object> Details { get; init; } = new Dictionary<string, object>();

    public TimeSpan? RetryAfter { get; init; }

    /// <summary>The one place that maps a refusal to a status of HTTP. 400: the request is wrong. 409: it does not fit the present state.</summary>
    public int Status => Code switch
    {
        "invalid_input" or "unknown_product" => StatusCodes.Status400BadRequest,
        "not_signed_in" or "sign_in_failed" => StatusCodes.Status401Unauthorized,
        "not_allowed" => StatusCodes.Status403Forbidden,
        "not_found" => StatusCodes.Status404NotFound,
        "price_changed" or "product_not_active" or "request_key_reused" or "wrong_status" or "user_name_taken"
            => StatusCodes.Status409Conflict,
        "request_too_large" => StatusCodes.Status413PayloadTooLarge,
        "unsupported_media_type" => StatusCodes.Status415UnsupportedMediaType,
        "too_many_requests" => StatusCodes.Status429TooManyRequests,
        "try_again" or "database_not_available" => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status500InternalServerError,
    };

    public static Refusal InvalidInput(params IReadOnlyList<FieldError> errors) =>
        new("invalid_input", "The input is not valid") { Details = Detail("errors", errors) };

    public static Refusal UnknownProduct(IReadOnlyList<RefusedProduct> products) =>
        new("unknown_product", "A product is not known") { Details = Detail("products", products) };

    public static Refusal ProductNotActive(IReadOnlyList<RefusedProduct> products) =>
        new("product_not_active", "A product cannot be ordered any more") { Details = Detail("products", products) };

    public static Refusal PriceChanged(IReadOnlyList<RefusedProduct> products) =>
        new("price_changed", "A price has changed") { Details = Detail("products", products) };

    public static Refusal WrongStatus(string currentStatus) =>
        new("wrong_status", "The status of the order does not allow this") { Details = Detail("currentStatus", currentStatus) };

    public static Refusal TooManyRequests(TimeSpan wait) =>
        new("too_many_requests", "Too many requests") { RetryAfter = wait };

    public static readonly Refusal RequestKeyReused =
        new("request_key_reused", "The request key was already used for another order");

    public static readonly Refusal UserNameTaken = new("user_name_taken", "The user name is taken");
    public static readonly Refusal SignInFailed = new("sign_in_failed", "The sign-in failed");
    public static readonly Refusal NotSignedIn = new("not_signed_in", "Not signed in");
    public static readonly Refusal NotAllowed = new("not_allowed", "Not allowed");
    public static readonly Refusal NotFound = new("not_found", "Not found");
    public static readonly Refusal RequestTooLarge = new("request_too_large", "The request is too large");

    public static readonly Refusal UnsupportedMediaType =
        new("unsupported_media_type", "The body must be sent as application/json");

    public static readonly Refusal TryAgain =
        new("try_again", "The operation could not be finished now. Try again") { RetryAfter = TimeSpan.FromSeconds(1) };

    public static readonly Refusal DatabaseNotAvailable = new("database_not_available", "The database is not available");
    public static readonly Refusal UnexpectedFailure = new("unexpected_failure", "An unexpected failure happened");

    private static Dictionary<string, object> Detail(string name, object value) => new() { [name] = value };
}

/// <summary>The result of a use case: a value, or the reason why there is none.</summary>
public sealed class Result<T>
    where T : notnull
{
    private readonly T? _value;

    private Result(T? value, Refusal? refusal)
    {
        _value = value;
        Refusal = refusal;
    }

    public Refusal? Refusal { get; }

    public T Value => Refusal is null
        ? _value!
        : throw new InvalidOperationException("A refused operation has no value.");

    public static implicit operator Result<T>(T value) => new(value, null);

    public static implicit operator Result<T>(Refusal refusal) => new(default, refusal);
}
