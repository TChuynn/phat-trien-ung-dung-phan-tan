using System.Data.Common;
using System.Text.Json;
using Contracts;
using Microsoft.EntityFrameworkCore;
using Persistence;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace KitchenWorker;

public sealed class KitchenConsumer(
    IServiceScopeFactory scopeFactory,
    ConnectionFactory connectionFactory,
    ILogger<KitchenConsumer> logger) : BackgroundService
{
    // Mô phỏng thời gian chế biến tại bếp.
    private static readonly TimeSpan PreparationTime = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StartupRetryDelay = TimeSpan.FromSeconds(2);
    private const int MaxStartupAttempts = 30;

    private IConnection? _connection;
    private IChannel? _consumeChannel;
    private IChannel? _publishChannel;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await WaitForDatabaseAsync(stoppingToken);

        _connection = await ConnectRabbitMqAsync(stoppingToken);
        _connection.ConnectionShutdownAsync += (_, args) =>
        {
            logger.LogWarning("Mất kết nối tới RabbitMQ: {ReplyText}", args.ReplyText);
            return Task.CompletedTask;
        };
        _connection.RecoverySucceededAsync += (_, _) =>
        {
            logger.LogInformation("Đã kết nối lại tới RabbitMQ");
            return Task.CompletedTask;
        };

        _consumeChannel = await _connection.CreateChannelAsync(cancellationToken: stoppingToken);
        _publishChannel = await _connection.CreateChannelAsync(cancellationToken: stoppingToken);

        await DeclareDurableQueueAsync(_consumeChannel, MessagingNames.KitchenOrdersQueue, stoppingToken);
        await DeclareDurableQueueAsync(_publishChannel, MessagingNames.OrderStatusChangedQueue, stoppingToken);

        await _consumeChannel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(_consumeChannel);
        consumer.ReceivedAsync += (_, ea) => HandleMessageAsync(ea, stoppingToken);

        await _consumeChannel.BasicConsumeAsync(
            queue: MessagingNames.KitchenOrdersQueue,
            autoAck: false,
            consumer: consumer,
            cancellationToken: stoppingToken);

        logger.LogInformation("Kitchen Worker đã sẵn sàng nhận đơn từ {QueueName}", MessagingNames.KitchenOrdersQueue);

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            if (_consumeChannel is not null)
            {
                await _consumeChannel.DisposeAsync();
            }

            if (_publishChannel is not null)
            {
                await _publishChannel.DisposeAsync();
            }

            if (_connection is not null)
            {
                await _connection.DisposeAsync();
            }
        }
    }

    private async Task WaitForDatabaseAsync(CancellationToken stoppingToken)
    {
        for (var attempt = 1; attempt <= MaxStartupAttempts; attempt++)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await db.Orders.AsNoTracking().AnyAsync(stoppingToken);
                logger.LogInformation("Cơ sở dữ liệu và schema đã sẵn sàng");
                return;
            }
            catch (DbException ex) when (attempt < MaxStartupAttempts)
            {
                logger.LogWarning(
                    ex,
                    "Cơ sở dữ liệu chưa sẵn sàng ở lần thử {Attempt}/{MaxAttempts}, thử lại sau {DelaySeconds} giây",
                    attempt,
                    MaxStartupAttempts,
                    StartupRetryDelay.TotalSeconds);
                await Task.Delay(StartupRetryDelay, stoppingToken);
            }
        }
    }

    private async Task<IConnection> ConnectRabbitMqAsync(CancellationToken stoppingToken)
    {
        for (var attempt = 1; attempt <= MaxStartupAttempts; attempt++)
        {
            try
            {
                var connection = await connectionFactory.CreateConnectionAsync(stoppingToken);
                logger.LogInformation("Đã kết nối tới RabbitMQ");
                return connection;
            }
            catch (BrokerUnreachableException ex) when (attempt < MaxStartupAttempts)
            {
                await DelayRabbitMqStartupAsync(ex, attempt, stoppingToken);
            }
            catch (RabbitMQClientException ex) when (attempt < MaxStartupAttempts)
            {
                await DelayRabbitMqStartupAsync(ex, attempt, stoppingToken);
            }
        }

        return await connectionFactory.CreateConnectionAsync(stoppingToken);
    }

    private async Task DelayRabbitMqStartupAsync(Exception ex, int attempt, CancellationToken stoppingToken)
    {
        logger.LogWarning(
            ex,
            "Kết nối RabbitMQ thất bại ở lần thử {Attempt}/{MaxAttempts}, thử lại sau {DelaySeconds} giây",
            attempt,
            MaxStartupAttempts,
            StartupRetryDelay.TotalSeconds);
        await Task.Delay(StartupRetryDelay, stoppingToken);
    }

    private static Task DeclareDurableQueueAsync(IChannel channel, string queueName, CancellationToken stoppingToken)
    {
        return channel.QueueDeclareAsync(
            queue: queueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: stoppingToken);
    }

    private async Task HandleMessageAsync(BasicDeliverEventArgs ea, CancellationToken stoppingToken)
    {
        KitchenOrderMessage? incoming;
        try
        {
            incoming = JsonSerializer.Deserialize<KitchenOrderMessage>(ea.Body.Span);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Không giải mã được thông điệp đơn hàng, loại bỏ thông điệp");
            await _consumeChannel!.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            return;
        }

        if (incoming is null)
        {
            logger.LogWarning("Thông điệp đơn hàng rỗng, loại bỏ thông điệp");
            await _consumeChannel!.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            return;
        }

        var orderId = incoming.OrderId;
        logger.LogInformation("Nhận đơn {OrderId} từ hàng đợi {QueueName}", orderId, MessagingNames.KitchenOrdersQueue);

        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == orderId, stoppingToken);
            if (order is null)
            {
                logger.LogWarning("Không tìm thấy đơn {OrderId} trong cơ sở dữ liệu, loại bỏ thông điệp", orderId);
                await _consumeChannel!.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
                return;
            }

            if (order.Status is OrderStatus.Ready or OrderStatus.Cancelled)
            {
                logger.LogInformation("Bỏ qua đơn {OrderId} vì đã ở trạng thái {Status}", orderId, order.Status);
                await _consumeChannel!.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
                return;
            }

            if (order.Status == OrderStatus.Pending)
            {
                order.Status = OrderStatus.Preparing;
                await db.SaveChangesAsync(stoppingToken);
                logger.LogInformation("Đã chuyển trạng thái đơn {OrderId} sang {Status}", orderId, OrderStatus.Preparing);
            }
            else
            {
                logger.LogInformation("Đơn {OrderId} đang ở trạng thái {Status}, tiếp tục xử lý", orderId, order.Status);
            }

            await PublishStatusAsync(orderId, OrderStatus.Preparing, stoppingToken);

            await Task.Delay(PreparationTime, stoppingToken);

            order.Status = OrderStatus.Ready;
            await db.SaveChangesAsync(stoppingToken);
            logger.LogInformation("Đã chuyển trạng thái đơn {OrderId} sang {Status}", orderId, OrderStatus.Ready);

            await PublishStatusAsync(orderId, OrderStatus.Ready, stoppingToken);

            await _consumeChannel!.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (DbException ex)
        {
            await HandleTransientFailureAsync(ex, orderId, ea.DeliveryTag, stoppingToken);
        }
        catch (DbUpdateException ex)
        {
            await HandleTransientFailureAsync(ex, orderId, ea.DeliveryTag, stoppingToken);
        }
        catch (BrokerUnreachableException ex)
        {
            await HandleTransientFailureAsync(ex, orderId, ea.DeliveryTag, stoppingToken);
        }
        catch (RabbitMQClientException ex)
        {
            await HandleTransientFailureAsync(ex, orderId, ea.DeliveryTag, stoppingToken);
        }
    }

    private async Task PublishStatusAsync(Guid orderId, OrderStatus status, CancellationToken stoppingToken)
    {
        var statusName = status.ToString();
        var message = new OrderStatusMessage(orderId, statusName, DateTimeOffset.UtcNow);
        var body = JsonSerializer.SerializeToUtf8Bytes(message);
        var properties = new BasicProperties
        {
            ContentType = "application/json",
            Persistent = true,
            MessageId = $"{orderId}:{statusName}"
        };

        await _publishChannel!.BasicPublishAsync(
            exchange: string.Empty,
            routingKey: MessagingNames.OrderStatusChangedQueue,
            mandatory: false,
            basicProperties: properties,
            body: body,
            cancellationToken: stoppingToken);

        logger.LogInformation(
            "Đã gửi sự kiện {Status} của đơn {OrderId} vào hàng đợi {QueueName}",
            statusName,
            orderId,
            MessagingNames.OrderStatusChangedQueue);
    }

    private async Task HandleTransientFailureAsync(
        Exception ex,
        Guid orderId,
        ulong deliveryTag,
        CancellationToken stoppingToken)
    {
        logger.LogError(
            ex,
            "Lỗi tạm thời khi xử lý đơn {OrderId}, thử lại sau {DelaySeconds} giây",
            orderId,
            RetryDelay.TotalSeconds);

        try
        {
            await Task.Delay(RetryDelay, stoppingToken);
            if (_consumeChannel is { IsOpen: true })
            {
                await _consumeChannel.BasicNackAsync(deliveryTag, multiple: false, requeue: true, cancellationToken: stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (RabbitMQClientException nackEx)
        {
            logger.LogWarning(nackEx, "Không thể gửi Nack cho đơn {OrderId} vì kênh RabbitMQ đã đóng", orderId);
        }
    }
}
