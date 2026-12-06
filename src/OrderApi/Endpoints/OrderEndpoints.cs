using Microsoft.EntityFrameworkCore;
using OrderApi.Contracts;
using OrderApi.Data;

namespace OrderApi.Endpoints;

public static class OrderEndpoints
{
    public static IEndpointRouteBuilder MapOrders(this IEndpointRouteBuilder app)
    {
        app.MapPost("/orders", CreateOrderAsync);
        app.MapGet("/orders/{id:guid}", GetOrderByIdAsync);
        app.MapGet("/orders", GetOrdersAsync);

        return app;
    }

    private static async Task<IResult> CreateOrderAsync(
        CreateOrderRequest request,
        AppDbContext db,
        ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger(typeof(OrderEndpoints).FullName!);
        var itemCount = request.Items?.Count ?? 0;

        logger.LogInformation(
            "Nhận yêu cầu tạo đơn từ khách hàng {CustomerName} với {ItemCount} dòng món",
            request.CustomerName,
            itemCount);

        if (string.IsNullOrWhiteSpace(request.CustomerName)
            || request.Items is null
            || request.Items.Count == 0
            || request.Items.Any(i => i is null || i.Quantity <= 0))
        {
            logger.LogWarning("Yêu cầu tạo đơn bị từ chối với mã lỗi {ErrorCode}", ErrorCodes.InvalidOrder);
            return Results.BadRequest(new ApiError(
                ErrorCodes.InvalidOrder,
                "Thông tin đơn hàng không hợp lệ: cần tên khách hàng, danh sách món không rỗng và số lượng dương."));
        }

        var groupedItems = request.Items
            .GroupBy(i => i.MenuItemId)
            .Select(g => new { MenuItemId = g.Key, Quantity = g.Sum(x => x.Quantity) })
            .ToList();

        var requestedIds = groupedItems.Select(i => i.MenuItemId).ToList();
        var menuItems = await db.MenuItems
            .AsNoTracking()
            .Where(m => requestedIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id);

        if (menuItems.Count != requestedIds.Count)
        {
            logger.LogWarning("Yêu cầu tạo đơn bị từ chối với mã lỗi {ErrorCode}", ErrorCodes.InvalidMenuItem);
            return Results.BadRequest(new ApiError(
                ErrorCodes.InvalidMenuItem,
                "Mã món ăn không tồn tại trong thực đơn."));
        }

        var order = new Order
        {
            Id = Guid.NewGuid(),
            CustomerName = request.CustomerName.Trim(),
            OrderedAt = DateTimeOffset.UtcNow,
            Status = OrderStatus.Pending,
            Items = groupedItems
                .Select(i => new OrderItem
                {
                    MenuItemId = i.MenuItemId,
                    Quantity = i.Quantity
                })
                .ToList()
        };

        db.Orders.Add(order);
        await db.SaveChangesAsync();

        logger.LogInformation("Đã lưu đơn {OrderId} ở trạng thái {Status}", order.Id, order.Status);

        var dto = ToOrderDto(order, menuItems);
        return Results.Created($"/orders/{order.Id}", dto);
    }

    private static async Task<IResult> GetOrderByIdAsync(Guid id, AppDbContext db)
    {
        var order = await db.Orders
            .AsNoTracking()
            .Include(o => o.Items)
            .ThenInclude(i => i.MenuItem)
            .FirstOrDefaultAsync(o => o.Id == id);

        if (order is null)
        {
            return Results.NotFound(new ApiError(
                ErrorCodes.OrderNotFound,
                $"Không tìm thấy đơn hàng với mã {id}."));
        }

        return Results.Ok(ToOrderDto(order));
    }

    private static async Task<IResult> GetOrdersAsync(AppDbContext db)
    {
        var orders = await db.Orders
            .AsNoTracking()
            .Include(o => o.Items)
            .ThenInclude(i => i.MenuItem)
            .OrderByDescending(o => o.OrderedAt)
            .ToListAsync();

        return Results.Ok(orders.Select(o => ToOrderDto(o)).ToList());
    }

    private static OrderDto ToOrderDto(Order order, IReadOnlyDictionary<int, MenuItem>? menuItems = null)
    {
        var items = order.Items
            .Select(i => new OrderItemDto(
                i.MenuItemId,
                menuItems is not null ? menuItems[i.MenuItemId].Name : i.MenuItem.Name,
                i.Quantity))
            .ToList();

        return new OrderDto(
            order.Id,
            order.CustomerName,
            order.Status.ToString(),
            order.OrderedAt,
            items);
    }
}
