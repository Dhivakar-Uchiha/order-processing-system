using OrderProcessing.Orders;

namespace OrderProcessing.Tests.Unit;

public sealed class OrderStatusTests
{
    [Theory]
    [InlineData(OrderStatus.Shipped, OrderStatus.Processing)]
    [InlineData(OrderStatus.Delivered, OrderStatus.Shipped)]
    [InlineData(OrderStatus.Pending, null)]
    [InlineData(OrderStatus.Processing, null)]
    [InlineData(OrderStatus.Cancelled, null)]
    public void TC_031_Table_of_the_moves(OrderStatus target, OrderStatus? expectedBefore) =>
        Assert.Equal(expectedBefore, OrderStatus.Before(target));
}
