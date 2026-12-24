using System.Text.Json;
using Contracts;
using Microsoft.AspNetCore.SignalR;
using NotificationService.Hubs;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace NotificationService;

public sealed class StatusEventConsumer(
    IHubContext<OrderHub> hubContext,
    ConnectionFactory connectionFactory,
    ILogger<StatusEventConsumer> logger) : BackgroundService
{
    private const string HubEventOrderStatusChanged = "OrderStatusChanged";
    private const int MaxStartupAttempts = 30;
    private static readonly TimeSpan StartupRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    private IConnection? _connection;
    private IChannel? _channel;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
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

        _channel = await _connection.CreateChannelAsync(cancellationToken: stoppingToken);
        await _channel.QueueDeclareAsync(
            queue: MessagingNames.OrderStatusChangedQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(_channel);
        consumer.ReceivedAsync += (_, ea) => HandleMessageAsync(ea, stoppingToken);

        await _channel.BasicConsumeAsync(
            queue: MessagingNames.OrderStatusChangedQueue,
            autoAck: false,
            consumer: consumer,
            cancellationToken: stoppingToken);

        logger.LogInformation(
            "Notification Service đã sẵn sàng nhận sự kiện từ {QueueName}",
            MessagingNames.OrderStatusChangedQueue);

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            if (_channel is not null)
            {
                await _channel.DisposeAsync();
            }

            if (_connection is not null)
            {
                await _connection.DisposeAsync();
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

    private async Task HandleMessageAsync(BasicDeliverEventArgs ea, CancellationToken stoppingToken)
    {
        OrderStatusMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<OrderStatusMessage>(ea.Body.Span);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Không giải mã được sự kiện trạng thái đơn hàng, loại bỏ thông điệp");
            await _channel!.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            return;
        }

        if (message is null)
        {
            logger.LogWarning("Sự kiện trạng thái đơn hàng rỗng, loại bỏ thông điệp");
            await _channel!.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            return;
        }

        logger.LogInformation(
            "Nhận sự kiện {OrderId} {Status} từ hàng đợi {QueueName}",
            message.OrderId,
            message.Status,
            MessagingNames.OrderStatusChangedQueue);

        try
        {
            var groupName = OrderGroups.ForOrder(message.OrderId);
            await hubContext.Clients
                .Group(groupName)
                .SendAsync(HubEventOrderStatusChanged, message, stoppingToken);

            logger.LogInformation(
                "Đã gửi thông báo {Status} của đơn {OrderId} tới nhóm {GroupName}",
                message.Status,
                message.OrderId,
                groupName);

            await _channel!.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (RabbitMQClientException ex)
        {
            await HandleTransientFailureAsync(ex, message.OrderId, ea.DeliveryTag, stoppingToken);
        }
        catch (IOException ex)
        {
            await HandleTransientFailureAsync(ex, message.OrderId, ea.DeliveryTag, stoppingToken);
        }
    }

    private async Task HandleTransientFailureAsync(
        Exception ex,
        Guid orderId,
        ulong deliveryTag,
        CancellationToken stoppingToken)
    {
        logger.LogError(
            ex,
            "Lỗi khi gửi thông báo cho đơn {OrderId}, thử lại sau {DelaySeconds} giây",
            orderId,
            RetryDelay.TotalSeconds);

        try
        {
            await Task.Delay(RetryDelay, stoppingToken);
            if (_channel is { IsOpen: true })
            {
                await _channel.BasicNackAsync(deliveryTag, multiple: false, requeue: true, cancellationToken: stoppingToken);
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
