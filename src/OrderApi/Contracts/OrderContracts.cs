namespace OrderApi.Contracts;

public record MenuItemDto(int Id, string Name, decimal Price);

public record CreateOrderRequest(string CustomerName, List<CreateOrderItemRequest> Items);

public record CreateOrderItemRequest(int MenuItemId, int Quantity);

public record OrderDto(
    Guid Id,
    string CustomerName,
    string Status,
    DateTimeOffset OrderedAt,
    List<OrderItemDto> Items);

public record OrderItemDto(int MenuItemId, string MenuItemName, int Quantity);

public record ApiError(string Code, string Message);

public static class ErrorCodes
{
    public const string InvalidOrder = "INVALID_ORDER";
    public const string InvalidMenuItem = "INVALID_MENU_ITEM";
    public const string OrderNotFound = "ORDER_NOT_FOUND";
    public const string QueueUnavailable = "QUEUE_UNAVAILABLE";
}
