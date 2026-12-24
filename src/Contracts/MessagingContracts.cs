namespace Contracts;

public static class MessagingNames
{
    public const string KitchenOrdersQueue = "kitchen.orders";
    public const string OrderStatusChangedQueue = "order.status.changed";
}

public sealed record KitchenOrderMessage(Guid OrderId, DateTimeOffset OrderedAt);

public sealed record OrderStatusMessage(Guid OrderId, string Status, DateTimeOffset UpdatedAt);
