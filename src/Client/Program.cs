using System.Net;
using System.Net.Http.Json;
using System.Text;
using Client;

Console.OutputEncoding = Encoding.UTF8;

var orderApiUrl = Environment.GetEnvironmentVariable("Services__OrderApiUrl");
if (string.IsNullOrWhiteSpace(orderApiUrl) || !Uri.TryCreate(orderApiUrl, UriKind.Absolute, out var baseUri))
{
    Console.WriteLine("Lỗi cấu hình: thiếu hoặc sai biến môi trường Services__OrderApiUrl.");
    return 1;
}

using var http = new HttpClient { BaseAddress = baseUri };

try
{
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

    Console.WriteLine($"  - Mã đơn: {createdOrder.Id}");
    Console.WriteLine($"  - Trạng thái ban đầu: {createdOrder.Status}");

    Console.WriteLine();
    Console.WriteLine($"3. Đọc lại chi tiết đơn (GET /orders/{createdOrder.Id}):");
    using var getOrderResponse = await http.GetAsync($"/orders/{createdOrder.Id}");
    if (!getOrderResponse.IsSuccessStatusCode)
    {
        Console.WriteLine($"Đọc lại đơn thất bại. Mã trạng thái: {(int)getOrderResponse.StatusCode} {getOrderResponse.StatusCode}");
        await PrintApiErrorAsync(getOrderResponse);
        return 1;
    }

    var fetchedOrder = await getOrderResponse.Content.ReadFromJsonAsync<OrderDto>();
    if (fetchedOrder is null)
    {
        Console.WriteLine("Không đọc được chi tiết đơn hàng.");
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

    return 0;
}
catch (HttpRequestException ex)
{
    Console.WriteLine($"Không kết nối được tới Order API ({orderApiUrl}): {ex.Message}");
    return 1;
}

static async Task PrintApiErrorAsync(HttpResponseMessage response)
{
    var error = await response.Content.ReadFromJsonAsync<ApiError>();
    if (error is not null)
    {
        Console.WriteLine($"  - Lỗi API [{error.Code}]: {error.Message}");
    }
}
