namespace OrderProcessing.Platform;

/// <summary>
/// What a function takes and gives, for the description of the interface (D-017). Only that description reads it. The usual
/// metadata of ASP.NET Core for a body would also change the routing: it refuses a wrong kind of body before the sign-in is checked.
/// </summary>
public sealed record FunctionDescription(string Summary, Type Answer)
{
    public Type? Body { get; init; }

    /// <summary>The status of a success, and a second one if there are two.</summary>
    public IReadOnlyList<int> Statuses { get; init; } = [StatusCodes.Status200OK];

    /// <summary>A 201 has the header Location with the address of the new entry.</summary>
    public bool HasLocation { get; init; }

    /// <summary>Names of the query and the header that the function reads.</summary>
    public IReadOnlyList<string> Parameters { get; init; } = [];

    /// <summary>The refusals of this function. Those that every function has are added by the description.</summary>
    public IReadOnlyList<Refusal> Refusals { get; init; } = [];
}

public static class FunctionDescriptions
{
    public static void Describe(this RouteHandlerBuilder function, FunctionDescription description) =>
        function.WithMetadata(description);
}
