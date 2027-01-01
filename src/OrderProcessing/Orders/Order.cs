namespace OrderProcessing.Orders;

/// <summary>What one customer asked to buy, at one moment. Its lines never change after it was saved.</summary>
public sealed class Order
{
    public required Guid Id { get; init; }
    public required Guid CustomerId { get; init; }
    public required OrderStatus Status { get; init; }
    public required decimal Total { get; init; }
    public required string? RequestKey { get; init; }
    public required DateTime CreatedAt { get; init; }
    public required DateTime UpdatedAt { get; init; }
    public List<OrderLine> Lines { get; init; } = [];
}

/// <summary>One product with its quantity and the unit price of the moment when the order was placed (BR-005).</summary>
public sealed class OrderLine
{
    public Guid OrderId { get; init; }
    public required Guid ProductId { get; init; }
    public required int Position { get; init; }
    public required int Quantity { get; init; }
    public required decimal UnitPrice { get; init; }

    public decimal LineTotal => Quantity * UnitPrice;
}
