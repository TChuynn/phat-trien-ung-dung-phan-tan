namespace OrderApi.Data;

public enum OrderStatus
{
    Pending,
    Preparing,
    Ready,
    Cancelled
}

public class MenuItem
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal Price { get; set; }
}

public class Order
{
    public Guid Id { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public DateTimeOffset OrderedAt { get; set; }
    public OrderStatus Status { get; set; }
    public List<OrderItem> Items { get; set; } = [];
}

public class OrderItem
{
    public Guid OrderId { get; set; }
    public int MenuItemId { get; set; }
    public int Quantity { get; set; }
    public Order Order { get; set; } = null!;
    public MenuItem MenuItem { get; set; } = null!;
}
