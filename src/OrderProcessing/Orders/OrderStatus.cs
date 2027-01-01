namespace OrderProcessing.Orders;

/// <summary>Where an order stands. An order has exactly one status at any time (BR-001).</summary>
public enum OrderStatus
{
    Pending,
    Processing,
    Shipped,
    Delivered,
    Cancelled,
}

/// <summary>The names that callers and the database use, and the moves that an Admin makes (BR-002).</summary>
public static class OrderStatuses
{
    private static readonly Dictionary<OrderStatus, string> Names = new()
    {
        [OrderStatus.Pending] = "PENDING",
        [OrderStatus.Processing] = "PROCESSING",
        [OrderStatus.Shipped] = "SHIPPED",
        [OrderStatus.Delivered] = "DELIVERED",
        [OrderStatus.Cancelled] = "CANCELLED",
    };

    private static readonly Dictionary<string, OrderStatus> ByName = Names.ToDictionary(pair => pair.Value, pair => pair.Key);

    public static IReadOnlyCollection<string> AllNames => Names.Values;

    public static string NameOf(OrderStatus status) => Names[status];

    public static OrderStatus Parse(string name) => ByName[name];

    extension(OrderStatus status)
    {
        /// <summary>
        /// The status that an order must have before an Admin sets the target, or null if an Admin never sets it. The
        /// other two moves are not here: the job (to PROCESSING) and the cancellation (to CANCELLED) each hold their one
        /// move in the condition of their own statement.
        /// </summary>
        public static OrderStatus? Before(OrderStatus target) => target switch
        {
            OrderStatus.Shipped => OrderStatus.Processing,
            OrderStatus.Delivered => OrderStatus.Shipped,
            _ => null,
        };

        /// <summary>Only the exact name counts. The usual conversion of C# would also accept a number or a list.</summary>
        public static OrderStatus? FromName(string? name) =>
            name is not null && ByName.TryGetValue(name, out var found) ? found : null;

        public string Name => NameOf(status);
    }
}
