namespace NotificationService.Hubs;

public static class OrderGroups
{
    public static string ForOrder(Guid orderId) => $"order:{orderId}";
}
