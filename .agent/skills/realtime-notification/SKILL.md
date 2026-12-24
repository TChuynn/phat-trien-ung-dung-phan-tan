---
name: realtime-notification
description: Cài đặt thông báo realtime bằng SignalR cho đề tài đặt món: SignalR Hub trong Notification Service (nhóm theo mã đơn, phương thức WatchOrder) và phần nhận thông báo trong Client (HubConnection, On, WithAutomaticReconnect, đăng ký lại nhóm khi kết nối lại, đọc lại trạng thái bằng REST). Dùng sau khi Order API và Client REST đã chạy được. Không nhận sự kiện từ RabbitMQ.
---

# Thông báo realtime bằng SignalR

Trước khi làm: đọc `project-guardrails` và `coding-convention.md`. `scaffold-solution`, `order-api-rest` và `console-client` phải xong và chạy được.

## Phạm vi
Làm: Hub trong `NotificationService`; phía `Client` kết nối hub, theo dõi đơn, in thông báo.
Không làm: consume RabbitMQ, logic của Kitchen Worker, đổi trạng thái đơn trong database. Chưa có thành phần nào phát sự kiện thật, nên đừng giả lập nguồn thông báo trong mã chạy thật (không `Task.Delay` giả chấm đơn, không `BackgroundService` giả).

## Hợp đồng chung
- Đường dẫn hub: `/hubs/orders`.
- Phương thức hub: `WatchOrder(string orderId)`. Client gọi để theo dõi một đơn.
- Tên thông điệp server gửi xuống client: `OrderStatusChanged`.
- Nội dung thông điệp: `OrderStatusMessage(Guid OrderId, string Status, DateTimeOffset UpdatedAt)`. `Status` là tên giá trị của `OrderStatus` (`Pending`, `Preparing`, `Ready`, `Cancelled`).
- Tên nhóm: `order:{orderId}`, tạo bởi một hàm tĩnh duy nhất dùng chung trong `NotificationService`.
- Ở giai đoạn này `Client` và `NotificationService` mỗi bên tự khai báo `OrderStatusMessage` của mình (không tham chiếu project của nhau). Skill `shared-libraries` sau đó sẽ chuyển nó vào project `Contracts` dùng chung.

## Phần 1: NotificationService

Cấu trúc gọn:
```
src/NotificationService/
├── Program.cs     # AddSignalR, MapHub<OrderHub>("/hubs/orders")
└── Hubs/
    ├── OrderHub.cs
    └── OrderGroups.cs   # hàm tĩnh tên nhóm, kèm record OrderStatusMessage
```
Không thêm gói NuGet (SignalR đã có sẵn trong SDK web).

`OrderHub`:
- Chỉ có `WatchOrder(string orderId)`: nếu `orderId` không phải `Guid` hợp lệ thì ném `HubException` với thông điệp tiếng Việt; nếu hợp lệ thì thêm kết nối vào nhóm `order:{id}` bằng `Groups.AddToGroupAsync`.
- Hub không chứa nghiệp vụ nào khác.

Logging (`ILogger`, kèm mã đơn): kết nối được thêm vào nhóm của đơn `{OrderId}`; yêu cầu `WatchOrder` bị từ chối vì mã không hợp lệ.

Địa chỉ lắng nghe lấy từ `ASPNETCORE_URLS`. Không bật CORS.

### Kiểm chứng đường đẩy (bắt buộc, dùng mã tạm thời)
Hiện chưa có nguồn thông báo thật, nên để kiểm chứng đường đẩy bằng `IHubContext<OrderHub>`:
1. Thêm tạm một endpoint `POST /debug/notify` nhận `{orderId, status}` và gửi `OrderStatusChanged` tới nhóm `order:{orderId}`.
2. Dùng nó cho các bước kiểm chứng ở phần 3.
3. **Xóa hoàn toàn endpoint này trước khi commit.** Sau khi xóa, `grep -ri "debug/notify" src/` không được trả kết quả nào và `git diff --cached` không được chứa nó. Không để lại dưới dạng comment hay cờ cấu hình.

Mã gửi thông điệp thật (gọi `IHubContext`) sẽ được viết khi nối RabbitMQ ở giai đoạn sau; không viết lớp bọc hay interface cho nó bây giờ.

## Phần 2: Client

Thêm gói `Microsoft.AspNetCore.SignalR.Client` phiên bản `10.0.0` vào `Client`. Không thêm gói khác.

Cấu hình: URL hub lấy từ biến môi trường `Services__NotificationHubUrl`, giá trị là URL đầy đủ gồm cả đường dẫn `/hubs/orders`. Thiếu biến thì in lỗi tiếng Việt và thoát với mã khác 0. Trong `docker-compose.yml`, cấp biến này cho service `client` bằng service name `notification-service` và đúng cổng đã khai báo.

Sửa luồng của `Client` (giữ nguyên các bước REST đã có, thêm phần realtime):
1. Trước khi gọi REST, dựng `HubConnection` bằng `HubConnectionBuilder().WithUrl(...).WithAutomaticReconnect().Build()`, đăng ký `On<OrderStatusMessage>("OrderStatusChanged", ...)` để in mã đơn, trạng thái, giờ cập nhật; rồi `StartAsync`.
2. Sau khi `POST /orders` trả `201`, gọi `InvokeAsync("WatchOrder", orderId)`.
3. Ngay sau `WatchOrder`, gọi lại `GET /orders/{id}` để in trạng thái hiện tại. Lý do (ghi bằng một comment ngắn): trạng thái có thể đã đổi trước khi client kịp đăng ký, và thông báo cũ không được gửi lại.
4. Xử lý sự kiện `connection.Reconnected`: kết nối mới không còn trong nhóm cũ nên phải gọi lại `WatchOrder` cho đơn đang theo dõi, rồi đọc lại trạng thái bằng REST. In một dòng thông báo khi đang kết nối lại và khi đã kết nối lại.
5. Chạy tiếp bước gửi yêu cầu sai như hiện tại.
6. Chờ thông báo trạng thái kết thúc (`Ready` hoặc `Cancelled`) bằng `TaskCompletionSource`, tối đa 30 giây. Hết hạn thì in dòng tiếng Việt nói rõ chưa nhận được thông báo kết thúc và in trạng thái đọc lại bằng REST; không coi đó là lỗi (mã thoát 0).
7. Dọn kết nối bằng `await using`.

Chưa có Kitchen Worker, nên khi chạy bình thường client sẽ chờ hết 30 giây và đơn vẫn ở `Pending`. Đó là hành vi đúng ở giai đoạn này; không rút ngắn thời gian chờ và không làm giả thông báo.

Lỗi kết nối hub: bắt đúng ngoại lệ tại một chỗ ở mức chương trình, in thông báo "không kết nối được tới Notification Service" kèm URL, thoát mã khác 0. Không bắt `Exception` chung.

## Phần 3: Hoàn thành khi

Dán kết quả thật cho từng mục:
1. `dotnet build` toàn solution không lỗi, không cảnh báo.
2. `docker compose build` thành công; `docker compose up -d postgres order-api notification-service` chạy ổn.
3. Chạy `client` ở nền, ghi output ra file. Xác nhận client in "đã kết nối" hub, tạo được đơn, in trạng thái `Pending` đọc lại bằng REST, và log của `notification-service` có dòng đã thêm kết nối vào nhóm của đúng mã đơn đó.
4. Trong lúc client đang chờ, gọi `POST /debug/notify` với mã đơn và `Preparing`, rồi `Ready`. Client phải in cả hai thông báo, rồi kết thúc sớm vì nhận `Ready`.
5. Cách ly nhóm: chạy hai client; gửi thông báo cho mã đơn của client thứ nhất, client thứ hai không được nhận gì.
6. `WatchOrder` với chuỗi không phải Guid: bị từ chối bằng `HubException`, có log ở server.
7. Kết nối lại: trong lúc client chờ, chạy `docker compose restart notification-service`. Client phải in thông báo đã kết nối lại; sau đó gửi `POST /debug/notify` cho đơn đó thì client vẫn nhận được (chứng tỏ đã đăng ký lại nhóm). Nếu bước này không đạt, nói rõ là không đạt, không đoán.
8. Đã xóa `/debug/notify` (kèm kết quả lệnh `grep`).
9. Commit: `Cài đặt thông báo realtime SignalR`. Báo cáo theo mục 7 của `project-guardrails`.
