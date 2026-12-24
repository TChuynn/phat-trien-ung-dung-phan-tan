---
name: order-api-publish
description: Làm cho Order API gửi đơn mới vào hàng đợi RabbitMQ kitchen.orders sau khi lưu database: kết nối dùng lại và tự tạo lại khi mất, hàng đợi và thông điệp bền, và nếu gửi thất bại thì đánh dấu đơn Cancelled và trả 503 QUEUE_UNAVAILABLE. Dùng sau shared-libraries. Không làm phần nhận đơn của bếp.
---

# Order API: gửi đơn vào RabbitMQ

Trước khi làm: đọc `project-guardrails` và `coding-convention.md`. `order-api-rest` và `shared-libraries` phải xong.

## Phạm vi
Làm: producer trong `OrderApi`.
Không làm: consumer, Kitchen Worker, đổi trạng thái sang `Preparing`/`Ready`, retry nền, outbox, exchange.

## Gói và cấu hình
- Thêm `RabbitMQ.Client` bản 7.x (API bất đồng bộ: `CreateConnectionAsync`, `CreateChannelAsync`, `BasicPublishAsync`). Tham chiếu thêm `Contracts`.
- Cấu hình đọc từ `RabbitMq:Host`, `RabbitMq:Port`, `RabbitMq:User`, `RabbitMq:Password` (biến môi trường `RabbitMq__...`). Thiếu giá trị nào thì ứng dụng ném `InvalidOperationException` thông điệp tiếng Việt ngay khi khởi động. Không có giá trị mặc định trong mã.
- `docker-compose.yml`: `order-api` có đủ biến trên và `depends_on` `rabbitmq` với `condition: service_healthy`.

## Producer (`src/OrderApi/Messaging/RabbitMqPublisher.cs`)
Một lớp singleton, không interface:
- Giữ **một kết nối dùng lại**, tạo lười ở lần gửi đầu và tạo lại nếu kết nối đã đóng. Bảo vệ việc tạo bằng `SemaphoreSlim`. Bật khôi phục tự động của thư viện.
- Mỗi lần gửi mở một channel riêng rồi giải phóng (không dùng chung một channel cho nhiều request đồng thời).
- Khai báo hàng đợi `MessagingNames.KitchenOrdersQueue` với `durable: true, exclusive: false, autoDelete: false`.
- Thông điệp: JSON (`System.Text.Json`) của `KitchenOrderMessage`, `ContentType = "application/json"`, `Persistent = true`, `MessageId` là mã đơn. Gửi qua exchange rỗng với `routingKey` là tên hàng đợi.
- Nhận `CancellationToken` và truyền xuống mọi lời gọi bất đồng bộ.

## Thay đổi ở `POST /orders`
Giữ nguyên kiểm tra dữ liệu, mã `201`, `Location` và `OrderDto`. Thêm tham số `CancellationToken` cho endpoint, và sau khi `SaveChangesAsync` thành công thì:
1. Gửi `KitchenOrderMessage(order.Id, order.OrderedAt)`.
2. Thành công: log `Đã gửi đơn {OrderId} vào hàng đợi kitchen.orders`, trả `201` như cũ.
3. Thất bại (không kết nối được hoặc gửi lỗi): ghi log lỗi, đổi trạng thái đơn thành `Cancelled` và lưu, rồi trả `503` với `ApiError("QUEUE_UNAVAILABLE", "Không gửi được đơn tới bếp. Vui lòng thử lại sau.")`. Dùng `Results.Json(error, statusCode: 503)`.

Chỉ bắt đúng các ngoại lệ kết nối/gửi của RabbitMQ. Để biết kiểu cụ thể, tắt RabbitMQ rồi quan sát ngoại lệ thật mà `POST /orders` ném ra, và chỉ bắt các kiểu đó. Không bắt `Exception`.

## Hoàn thành khi (dán kết quả thật)
1. `dotnet build` không lỗi, không cảnh báo; `docker compose build order-api` thành công.
2. Khởi động `postgres rabbitmq order-api`. `POST /orders` hợp lệ trả `201`. `docker compose exec rabbitmq rabbitmqctl list_queues name messages consumers` cho thấy `kitchen.orders` có 1 thông điệp, 0 consumer.
3. `docker compose restart rabbitmq`: hàng đợi vẫn còn thông điệp vừa gửi. Chờ healthy rồi `POST /orders` lần nữa vẫn `201`, không cần khởi động lại `order-api`.
4. `docker compose stop rabbitmq`, rồi `POST /orders`: trả `503` + `QUEUE_UNAVAILABLE`; `GET /orders/{id}` của đơn vừa tạo có trạng thái `Cancelled`; log của `order-api` có dòng lỗi kèm mã đơn.
5. `docker compose start rabbitmq` rồi `POST /orders`: lại `201`.
6. Các kiểm tra cũ của `order-api-rest` vẫn đạt (menu, `GET /orders/{id}`, hai trường hợp `400`).
7. Dọn dữ liệu thử: `rabbitmqctl purge_queue kitchen.orders`; ghi rõ các đơn thử còn nằm trong database.
8. Commit: `Order API gửi đơn vào RabbitMQ`. Báo cáo theo mục 7 của `project-guardrails`.
