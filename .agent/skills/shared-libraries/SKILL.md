---
name: shared-libraries
description: Tách hai thư viện dùng chung cho hệ thống đặt món: Contracts (tên hàng đợi và thông điệp RabbitMQ/SignalR) và Persistence (entity, OrderStatus, AppDbContext dùng chung cho order-api và kitchen-worker). Chuyển mã đã có sang đó, sửa Dockerfile, chạy lại kiểm tra hồi quy. Dùng trước khi làm RabbitMQ.
---

# Thư viện dùng chung: Contracts và Persistence

Trước khi làm: đọc `project-guardrails` và `coding-convention.md`. Các giai đoạn trước (khung solution, Order API, Client, realtime) phải xong và chạy được.

Mục đích: Order API và Kitchen Worker cùng đọc/ghi một database và cùng hiểu một loại thông điệp. Dùng chung mã để hai bên không lệch nhau mà chỉ lộ lỗi lúc chạy. Đây là bước tái cấu trúc: **không đổi hành vi nào** của hệ thống.

## Phạm vi
Làm: tạo 2 class library, chuyển mã đã có sang, sửa tham chiếu và Dockerfile.
Không làm: thêm chức năng, thêm thông điệp ngoài danh sách dưới đây, thêm thư viện dùng chung thứ ba.

## 1. Project `Contracts` (`src/Contracts`)
Class library `net10.0`, không gói NuGet, namespace `Contracts`.
- `MessagingNames` (static class, hằng `const string`): `KitchenOrdersQueue = "kitchen.orders"`, `OrderStatusChangedQueue = "order.status.changed"`.
- `KitchenOrderMessage(Guid OrderId, DateTimeOffset OrderedAt)`: Order API gửi cho bếp. Chi tiết đơn Kitchen Worker đọc từ database.
- `OrderStatusMessage(Guid OrderId, string Status, DateTimeOffset UpdatedAt)`: sự kiện đổi trạng thái, cũng là nội dung SignalR gửi xuống client. `Status` là tên của giá trị `OrderStatus`.

Các record là `sealed record`. Không thêm kiểu nào khác.

## 2. Project `Persistence` (`src/Persistence`)
Class library `net10.0`, namespace `Persistence`, gói `Npgsql.EntityFrameworkCore.PostgreSQL` (chuyển từ `OrderApi` sang đây; gỡ khỏi `OrderApi` nếu không còn dùng trực tiếp).
- Chuyển từ `OrderApi/Data` sang: `MenuItem`, `Order`, `OrderItem`, `OrderStatus`, `AppDbContext` (giữ nguyên cấu hình mô hình: độ chính xác `decimal`, enum lưu dạng chuỗi...). Đổi namespace.
- Thêm một extension method `AddPersistence(this IServiceCollection services, string connectionString)` đăng ký `AppDbContext` với `UseNpgsql`.
- Phần seed món ăn và vòng lặp thử lại khi khởi tạo schema **ở lại trong `OrderApi`** (chỉ Order API tạo schema và seed).

## 3. Tham chiếu và mã trùng lặp
- `OrderApi` tham chiếu `Persistence`; gọi `AddPersistence(...)` thay cho `AddDbContext` cũ.
- `NotificationService` và `Client` tham chiếu `Contracts`. Xóa bản khai báo `OrderStatusMessage` cục bộ ở cả hai nơi, dùng kiểu từ `Contracts`. Hàm tên nhóm `OrderGroups` ở lại trong `NotificationService`.
- DTO của REST (`OrderDto`, `CreateOrderRequest`...) vẫn do `OrderApi` và `Client` tự khai báo như cũ. Không chuyển vào `Contracts`.
- Thêm hai project mới vào solution.

## 4. Dockerfile
Build context vẫn là thư mục gốc. Với mỗi project có tham chiếu tới thư viện dùng chung, thêm `COPY` thư mục `src/Contracts` và/hoặc `src/Persistence` trước bước restore/publish. Cập nhật đủ cho `OrderApi`, `NotificationService`, `Client`.

## Hoàn thành khi (kiểm tra hồi quy, dán kết quả thật)
1. `dotnet build` toàn solution không lỗi, không cảnh báo.
2. `git grep "record OrderStatusMessage"` chỉ ra đúng một nơi (trong `Contracts`).
3. `docker compose build` thành công cho cả 4 project.
4. Chạy lại bộ kiểm tra của `order-api-rest` (menu `200`; tạo đơn `201`; đọc đơn `200`/`404`; hai trường hợp `400`; danh sách đơn; khởi động lại vẫn còn dữ liệu).
5. Chạy `docker compose run --rm client` và xác nhận client vẫn kết nối hub, tạo đơn, đọc lại đơn như trước (chưa có bếp nên vẫn chờ hết thời gian chờ và đơn ở `Pending`).
6. Commit: `Tách thư viện dùng chung Contracts và Persistence`. Báo cáo theo mục 7 của `project-guardrails`.
