namespace NotificationService.Hubs;

public static class OrderGroups
{
    public static string ForOrder(Guid orderId) => $"order:{orderId}";
}

public record OrderStatusMessage(Guid OrderId, string Status, DateTimeOffset UpdatedAt);
