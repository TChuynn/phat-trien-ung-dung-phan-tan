---
name: notification-consumer
description: Cho Notification Service nhận sự kiện OrderStatusMessage từ hàng đợi order.status.changed bằng BackgroundService rồi đẩy tới đúng nhóm SignalR của đơn; ack thủ công, tự kết nối lại RabbitMQ. Hoàn tất luồng end-to-end Client, Order API, Kitchen Worker, Notification Service, Client. Dùng sau kitchen-worker.
---

# Notification Service: nhận sự kiện và đẩy realtime

Trước khi làm: đọc `project-guardrails` và `coding-convention.md`. `realtime-notification`, `shared-libraries` và `kitchen-worker` phải xong.

## Phạm vi
Làm: consumer chạy nền trong `NotificationService`, gửi qua `IHubContext<OrderHub>`, kiểm chứng toàn luồng.
Không làm: sửa Hub, thêm kênh khác, lưu thông báo, truy cập database.

## Gói và cấu hình
- Thêm `RabbitMQ.Client` bản 7.x; `NotificationService` đã tham chiếu `Contracts`.
- Cấu hình `RabbitMq__Host/Port/User/Password`; thiếu thì lỗi tiếng Việt khi khởi động, không có mặc định trong mã.
- `docker-compose.yml`: `notification-service` có các biến trên, `restart: unless-stopped`, `depends_on` `rabbitmq` với `condition: service_healthy`.

## Cài đặt
Một `BackgroundService` tên `StatusEventConsumer` (đăng ký bằng `AddHostedService`), nhận `IHubContext<OrderHub>` và `ILogger`.
- Khởi động: kết nối RabbitMQ (bật khôi phục tự động) với vòng lặp thử lại tối đa 30 lần, cách nhau 2 giây; hết lần thì ném ngoại lệ để container tự khởi động lại.
- Khai báo hàng đợi bền `order.status.changed` (`MessagingNames.OrderStatusChangedQueue`), `BasicConsumeAsync` với `autoAck: false`.
- Mỗi thông điệp:
  1. Giải mã `OrderStatusMessage`. Không đọc được: log cảnh báo, `Nack(requeue: false)`.
  2. Gửi `OrderStatusChanged` tới nhóm `order:{OrderId}` (dùng đúng hàm tên nhóm của `OrderGroups`), nội dung là chính `OrderStatusMessage`.
  3. `Ack` sau khi gửi xong. Nếu không có client nào trong nhóm thì thông báo bị bỏ, vẫn `Ack` (client có thể đọc lại bằng REST).
  4. Lỗi khi gửi: log lỗi, `Nack(requeue: true)` sau khi chờ 5 giây.
- Thông điệp có thể bị giao lại, nên client có thể nhận trùng một thông báo; không cần xử lý thêm.
- Logging kèm mã đơn: nhận sự kiện `{OrderId}` `{Status}`; đã gửi tới nhóm; lỗi.

## Hoàn thành khi (dán kết quả thật)
1. `dotnet build` không lỗi, không cảnh báo; `docker compose build` thành công.
2. Khởi động toàn bộ hệ thống: `docker compose up -d postgres rabbitmq order-api kitchen-worker notification-service`.
3. **Luồng đầy đủ:** `docker compose run --rm client`. Output phải cho thấy: kết nối hub; tạo đơn; trạng thái đọc lại; thông báo `Preparing` rồi `Ready` do server đẩy; client **kết thúc ngay khi nhận `Ready`** (không chờ hết thời gian chờ). Log của `kitchen-worker` và `notification-service` có các dòng tương ứng cùng mã đơn.
4. Cách ly: chạy hai client cùng lúc; mỗi client chỉ nhận thông báo của đơn mình.
5. Chịu lỗi: `docker compose stop notification-service`, tạo một đơn bằng `curl` và chờ nó `Ready`, `start` lại `notification-service`; kiểm tra `rabbitmqctl list_queues` cho thấy `order.status.changed` về 0 (thông điệp tồn đọng được tiêu thụ).
6. Chịu RabbitMQ khởi động lại: `docker compose restart rabbitmq`; sau đó chạy lại client như ở mục 3 và vẫn nhận đủ thông báo; log `notification-service` có dấu hiệu kết nối lại.
7. Khởi động nguội: `docker compose down -v` rồi `docker compose up -d`, chờ ổn định rồi chạy lại mục 3.
8. Đối chiếu từng chức năng 1 đến 8 trong đề tài với bằng chứng ở trên; nêu rõ mục nào chưa có bằng chứng.
9. Commit: `Notification Service nhận sự kiện và đẩy realtime`. Báo cáo theo mục 7 của `project-guardrails`.
