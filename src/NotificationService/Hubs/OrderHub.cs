using Microsoft.AspNetCore.SignalR;

namespace NotificationService.Hubs;

public class OrderHub(ILogger<OrderHub> logger) : Hub
{
    public async Task WatchOrder(string orderId)
    {
        if (!Guid.TryParse(orderId, out var parsedOrderId))
        {
            logger.LogWarning("Yêu cầu WatchOrder bị từ chối vì mã đơn không hợp lệ: {OrderId}", orderId);
            throw new HubException("Mã đơn hàng không hợp lệ.");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, OrderGroups.ForOrder(parsedOrderId));
        logger.LogInformation(
            "Kết nối {ConnectionId} đã được thêm vào nhóm của đơn {OrderId}",
            Context.ConnectionId,
            parsedOrderId);
    }
}
