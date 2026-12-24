using System.Net;
using System.Net.Http.Json;
using System.Text;
using Client;
using Contracts;
using Microsoft.AspNetCore.SignalR.Client;

const string StatusReady = "Ready";
const string StatusCancelled = "Cancelled";
const string HubMethodWatchOrder = "WatchOrder";
const string HubEventOrderStatusChanged = "OrderStatusChanged";

Console.OutputEncoding = Encoding.UTF8;

var orderApiUrl = Environment.GetEnvironmentVariable("Services__OrderApiUrl");
if (string.IsNullOrWhiteSpace(orderApiUrl) || !Uri.TryCreate(orderApiUrl, UriKind.Absolute, out var orderApiUri))
{
    Console.WriteLine("Lỗi cấu hình: thiếu hoặc sai biến môi trường Services__OrderApiUrl.");
    return 1;
}

var notificationHubUrl = Environment.GetEnvironmentVariable("Services__NotificationHubUrl");
if (string.IsNullOrWhiteSpace(notificationHubUrl) || !Uri.TryCreate(notificationHubUrl, UriKind.Absolute, out var hubUri))
{
    Console.WriteLine("Lỗi cấu hình: thiếu hoặc sai biến môi trường Services__NotificationHubUrl.");
    return 1;
}

using var http = new HttpClient { BaseAddress = orderApiUri };

var targetName = "Notification Service";
var targetUrl = notificationHubUrl;

try
{
    await using var connection = new HubConnectionBuilder()
        .WithUrl(hubUri)
        .WithAutomaticReconnect()
        .Build();

    Guid? trackedOrderId = null;
    var terminalTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

    connection.On<OrderStatusMessage>(HubEventOrderStatusChanged, message =>
    {
        Console.WriteLine(
            $"[Realtime] Đơn {message.OrderId} -> {message.Status} (lúc {message.UpdatedAt:O})");

        if (message.Status is StatusReady or StatusCancelled)
        {
            terminalTcs.TrySetResult(message.Status);
        }
    });

    connection.Reconnecting += _ =>
    {
        Console.WriteLine("Đang kết nối lại tới Notification Service...");
        return Task.CompletedTask;
    };

    connection.Reconnected += async _ =>
    {
        Console.WriteLine("Đã kết nối lại tới Notification Service.");
        if (trackedOrderId is not Guid orderId)
        {
            return;
        }

        await connection.InvokeAsync(HubMethodWatchOrder, orderId.ToString());
        var refreshed = await FetchOrderAsync(http, orderId);
        if (refreshed is not null)
        {
            Console.WriteLine($"  - Trạng thái đọc lại sau khi kết nối lại: {refreshed.Status}");
        }
    };

    await connection.StartAsync();
    Console.WriteLine($"Đã kết nối tới Notification Service ({notificationHubUrl}).");

    targetName = "Order API";
    targetUrl = orderApiUrl;

    Console.WriteLine();
    Console.WriteLine("1. Lấy danh sách món ăn (GET /menu):");
    using var menuResponse = await http.GetAsync("/menu");
    if (!menuResponse.IsSuccessStatusCode)
    {
        Console.WriteLine($"Lấy thực đơn thất bại. Mã trạng thái: {(int)menuResponse.StatusCode} {menuResponse.StatusCode}");
        await PrintApiErrorAsync(menuResponse);
        return 1;
    }

    var menu = await menuResponse.Content.ReadFromJsonAsync<List<MenuItemDto>>();
    if (menu is null || menu.Count == 0)
    {
        Console.WriteLine("Thực đơn trống, không thể tạo đơn.");
        return 1;
    }

    foreach (var item in menu)
    {
        Console.WriteLine($"  - [{item.Id}] {item.Name}: {item.Price:N0} đ");
    }

    Console.WriteLine();
    Console.WriteLine("2. Tạo đơn mới (POST /orders):");
    var firstItem = menu[0];
    var createRequest = new CreateOrderRequest(
        "Nguyễn Văn A",
        [new CreateOrderItemRequest(firstItem.Id, 2)]);

    using var createResponse = await http.PostAsJsonAsync("/orders", createRequest);
    if (createResponse.StatusCode != HttpStatusCode.Created)
    {
        Console.WriteLine($"Tạo đơn thất bại. Mã trạng thái: {(int)createResponse.StatusCode} {createResponse.StatusCode}");
        await PrintApiErrorAsync(createResponse);
        return 1;
    }

    var createdOrder = await createResponse.Content.ReadFromJsonAsync<OrderDto>();
    if (createdOrder is null)
    {
        Console.WriteLine("Không đọc được dữ liệu đơn hàng vừa tạo.");
        return 1;
    }

    trackedOrderId = createdOrder.Id;
    Console.WriteLine($"  - Mã đơn: {createdOrder.Id}");
    Console.WriteLine($"  - Trạng thái ban đầu: {createdOrder.Status}");

    targetName = "Notification Service";
    targetUrl = notificationHubUrl;
    await connection.InvokeAsync(HubMethodWatchOrder, createdOrder.Id.ToString());
    targetName = "Order API";
    targetUrl = orderApiUrl;

    Console.WriteLine();
    Console.WriteLine($"3. Đọc lại chi tiết đơn (GET /orders/{createdOrder.Id}):");
    // Trạng thái có thể đã đổi trước khi client kịp đăng ký nhóm, và thông báo cũ không được gửi lại.
    var fetchedOrder = await FetchOrderAsync(http, createdOrder.Id);
    if (fetchedOrder is null)
    {
        return 1;
    }

    Console.WriteLine($"  - Khách hàng: {fetchedOrder.CustomerName}");
    Console.WriteLine($"  - Trạng thái: {fetchedOrder.Status}");

    Console.WriteLine();
    Console.WriteLine("4. Gửi yêu cầu đặt món không hợp lệ (POST /orders):");
    var invalidRequest = new CreateOrderRequest(string.Empty, []);
    using var invalidResponse = await http.PostAsJsonAsync("/orders", invalidRequest);
    Console.WriteLine($"  - Mã trạng thái nhận được: {(int)invalidResponse.StatusCode} {invalidResponse.StatusCode}");
    if (!invalidResponse.IsSuccessStatusCode)
    {
        await PrintApiErrorAsync(invalidResponse);
    }

    Console.WriteLine();
    Console.WriteLine("5. Chờ thông báo trạng thái kết thúc (tối đa 30 giây)...");
    var completedTask = await Task.WhenAny(terminalTcs.Task, Task.Delay(TimeSpan.FromSeconds(30)));
    if (completedTask == terminalTcs.Task)
    {
        var finalStatus = await terminalTcs.Task;
        Console.WriteLine($"Đã nhận thông báo trạng thái kết thúc: {finalStatus}.");
    }
    else
    {
        Console.WriteLine("Hết thời gian chờ (30 giây), chưa nhận được thông báo trạng thái kết thúc.");
        var latestOrder = await FetchOrderAsync(http, createdOrder.Id);
        if (latestOrder is not null)
        {
            Console.WriteLine($"  - Trạng thái đọc lại từ REST: {latestOrder.Status}");
        }
    }

    return 0;
}
catch (HttpRequestException ex)
{
    Console.WriteLine($"Không kết nối được tới {targetName} ({targetUrl}): {ex.Message}");
    return 1;
}

static async Task<OrderDto?> FetchOrderAsync(HttpClient http, Guid orderId)
{
    using var response = await http.GetAsync($"/orders/{orderId}");
    if (!response.IsSuccessStatusCode)
    {
        Console.WriteLine($"Đọc lại đơn thất bại. Mã trạng thái: {(int)response.StatusCode} {response.StatusCode}");
        await PrintApiErrorAsync(response);
        return null;
    }

    var order = await response.Content.ReadFromJsonAsync<OrderDto>();
    if (order is null)
    {
        Console.WriteLine("Không đọc được chi tiết đơn hàng.");
    }

    return order;
}

static async Task PrintApiErrorAsync(HttpResponseMessage response)
{
    var error = await response.Content.ReadFromJsonAsync<ApiError>();
    if (error is not null)
    {
        Console.WriteLine($"  - Lỗi API [{error.Code}]: {error.Message}");
    }
}
