namespace OrderProcessing.Platform;

/// <summary>The names of the permissions. Which role has which one stands in the start of the application.</summary>
public static class Permissions
{
    public const string ProductsRead = "products.read";
    public const string ProductsManage = "products.manage";
    public const string OrdersPlace = "orders.place";
    public const string OrdersRead = "orders.read";
    public const string OrdersCancel = "orders.cancel";
    public const string OrdersMove = "orders.move";

    /// <summary>No permission, but the rule of the one function for unknown addresses: signed in is enough.</summary>
    public const string SignedIn = "signed-in";

    public static readonly IReadOnlyList<string> All =
        [ProductsRead, ProductsManage, OrdersPlace, OrdersRead, OrdersCancel, OrdersMove];
}
