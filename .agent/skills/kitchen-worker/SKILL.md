---
name: kitchen-worker
description: Cài đặt Kitchen Worker: nhận đơn từ hàng đợi kitchen.orders (ack thủ công, prefetch 1, xử lý đúng thứ tự), chuyển trạng thái Pending sang Preparing rồi Ready trong database, phát sự kiện OrderStatusMessage vào hàng đợi order.status.changed, chịu lỗi và xử lý lặp an toàn. Dùng sau order-api-publish.
---

# Kitchen Worker

Trước khi làm: đọc `project-guardrails` và `coding-convention.md`. `shared-libraries` và `order-api-publish` phải xong.

## Phạm vi
Làm: consumer, cập nhật trạng thái, phát sự kiện.
Không làm: nhận sự kiện hay gửi SignalR (việc của `notification-consumer`), nhiều worker, dead-letter queue, hủy đơn.

## Gói và cấu hình
- Thêm `RabbitMQ.Client` bản 7.x; tham chiếu `Contracts` và `Persistence`. Dùng `AddPersistence(...)`.
- Cấu hình: `ConnectionStrings__Default`, `RabbitMq__Host/Port/User/Password`; thiếu thì lỗi tiếng Việt khi khởi động, không có mặc định trong mã.
- `docker-compose.yml`: `kitchen-worker` có các biến trên, `restart: unless-stopped`, `depends_on` với `condition: service_healthy` cho `postgres` và `rabbitmq`.

## Cấu trúc
`Program.cs` đăng ký host, `AddPersistence` và một `BackgroundService` tên `KitchenConsumer`. Không thêm lớp khác trừ khi thật sự cần. Hằng có tên rõ nghĩa trong `KitchenConsumer`:
- `PreparationTime = 5 giây` (mô phỏng thời gian chế biến; ghi một comment ngắn nói đây là mô phỏng),
- `RetryDelay = 5 giây`,
- khởi động: tối đa 30 lần thử, cách nhau 2 giây.

## Khởi động (tự phục hồi)
1. Chờ database và schema sẵn sàng: thử `db.Orders.AsNoTracking().AnyAsync()` trong vòng lặp thử lại; chỉ bắt ngoại lệ database. Worker **không** tạo schema (Order API tạo).
2. Kết nối RabbitMQ (bật khôi phục tự động) trong vòng lặp thử lại tương tự. Tạo channel nhận và một channel riêng để gửi sự kiện.
3. Khai báo cả hai hàng đợi bền (`kitchen.orders`, `order.status.changed`).
4. `BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false)` để mỗi lần chỉ xử lý một đơn, đúng thứ tự đến trước làm trước.
5. `BasicConsumeAsync` với `autoAck: false`.
Hết số lần thử thì ném ngoại lệ để container dừng và được khởi động lại.

## Xử lý mỗi thông điệp
Dùng một scope mới (một `AppDbContext` mới) cho mỗi thông điệp.
1. Giải mã `KitchenOrderMessage`. Không đọc được hoặc `null`: log cảnh báo, `BasicNackAsync(requeue: false)`.
2. Đọc đơn theo `OrderId`. Không có: log cảnh báo, `Nack(requeue: false)`.
3. Nếu trạng thái là `Ready` hoặc `Cancelled`: log thông tin (đơn đã xử lý), `Ack`, kết thúc. (Thông điệp có thể bị giao lại.)
4. Nếu là `Pending`: đổi thành `Preparing`, lưu. Nếu đã là `Preparing` (xử lý dở lần trước): giữ nguyên. Gửi sự kiện `Preparing`.
5. Chờ `PreparationTime`.
6. Đổi thành `Ready`, lưu, gửi sự kiện `Ready`.
7. `BasicAckAsync`.

Sự kiện là `OrderStatusMessage(OrderId, tên trạng thái, DateTimeOffset.UtcNow)` dạng JSON, `Persistent = true`, gửi vào `order.status.changed` qua exchange rỗng.

Lỗi tạm thời (database hoặc RabbitMQ) ở bước 2 đến 7: log lỗi kèm mã đơn, chờ `RetryDelay`, `BasicNackAsync(requeue: true)`. Chỉ bắt đúng các loại ngoại lệ database/RabbitMQ, không bắt `Exception`. Khi host dừng (`stoppingToken`) thì thoát gọn, không ack.

Logging kèm mã đơn: nhận đơn; đổi trạng thái; đã gửi sự kiện; bỏ qua đơn đã xử lý; lỗi.

## Hoàn thành khi (dán kết quả thật)
1. `dotnet build` không lỗi, không cảnh báo; `docker compose build` thành công.
2. Khởi động `postgres rabbitmq order-api kitchen-worker`. `POST /orders`: log cho thấy `Preparing`, sau khoảng 5 giây là `Ready`; `GET /orders/{id}` trả `Ready`; `rabbitmqctl list_queues` cho thấy `kitchen.orders` có 0 thông điệp và `order.status.changed` có 2 (chưa có consumer).
3. Thứ tự: gửi nhanh 3 đơn liên tiếp; log cho thấy xử lý theo đúng thứ tự tạo.
4. Chịu dừng worker: `docker compose stop kitchen-worker`, tạo 2 đơn, `start` lại: cả hai đơn đều đi đến `Ready`.
5. Chịu worker chết giữa chừng: tạo đơn, trong 5 giây chờ chạy `docker compose kill kitchen-worker`, `start` lại: đơn đó đến `Ready` (xử lý lại đúng, không kẹt ở `Preparing`).
6. Chịu RabbitMQ khởi động lại: `docker compose restart rabbitmq` khi worker rảnh, sau đó tạo đơn mới vẫn đến `Ready`; log worker có dấu hiệu kết nối lại.
7. Khởi động nguội: `docker compose down -v` rồi `docker compose up -d`; log `kitchen-worker` cho thấy nó chờ rồi tự chạy được khi database và schema sẵn sàng, không thoát vĩnh viễn.
8. Dọn: `purge_queue order.status.changed`. Ghi rõ các đơn thử còn lại.
9. Commit: `Cài đặt Kitchen Worker`. Báo cáo theo mục 7 của `project-guardrails`.
