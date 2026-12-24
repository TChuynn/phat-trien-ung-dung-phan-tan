using Contracts;
using Microsoft.EntityFrameworkCore;
using OrderApi.Contracts;
using OrderApi.Messaging;
using Persistence;
using RabbitMQ.Client.Exceptions;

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
        RabbitMqPublisher publisher,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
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
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Đã lưu đơn {OrderId} ở trạng thái {Status}", order.Id, order.Status);

        try
        {
            await publisher.PublishOrderAsync(
                new KitchenOrderMessage(order.Id, order.OrderedAt),
                cancellationToken);

            logger.LogInformation(
                "Đã gửi đơn {OrderId} vào hàng đợi {QueueName}",
                order.Id,
                MessagingNames.KitchenOrdersQueue);
        }
        catch (BrokerUnreachableException ex)
        {
            return await HandlePublishFailureAsync(ex, order, db, logger, cancellationToken);
        }
        catch (RabbitMQClientException ex)
        {
            return await HandlePublishFailureAsync(ex, order, db, logger, cancellationToken);
        }

        var dto = ToOrderDto(order, menuItems);
        return Results.Created($"/orders/{order.Id}", dto);
    }

    private static async Task<IResult> HandlePublishFailureAsync(
        Exception ex,
        Order order,
        AppDbContext db,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        logger.LogError(
            ex,
            "Không gửi được đơn {OrderId} vào hàng đợi {QueueName}",
            order.Id,
            MessagingNames.KitchenOrdersQueue);

        order.Status = OrderStatus.Cancelled;
        await db.SaveChangesAsync(cancellationToken);

        return Results.Json(
            new ApiError(ErrorCodes.QueueUnavailable, "Không gửi được đơn tới bếp. Vui lòng thử lại sau."),
            statusCode: StatusCodes.Status503ServiceUnavailable);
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
