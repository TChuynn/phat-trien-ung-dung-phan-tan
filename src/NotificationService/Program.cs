using NotificationService;
using NotificationService.Hubs;
using RabbitMQ.Client;

var builder = WebApplication.CreateBuilder(args);

var rabbitHost = GetRequiredConfig(builder.Configuration, "RabbitMq:Host");
var rabbitPortRaw = GetRequiredConfig(builder.Configuration, "RabbitMq:Port");
if (!int.TryParse(rabbitPortRaw, out var rabbitPort) || rabbitPort <= 0)
{
    throw new InvalidOperationException("Cấu hình RabbitMq:Port không hợp lệ.");
}

var rabbitUser = GetRequiredConfig(builder.Configuration, "RabbitMq:User");
var rabbitPassword = GetRequiredConfig(builder.Configuration, "RabbitMq:Password");

var rabbitFactory = new ConnectionFactory
{
    HostName = rabbitHost,
    Port = rabbitPort,
    UserName = rabbitUser,
    Password = rabbitPassword,
    AutomaticRecoveryEnabled = true
};

builder.Services.AddSignalR();
builder.Services.AddSingleton(rabbitFactory);
builder.Services.AddHostedService<StatusEventConsumer>();

var app = builder.Build();

app.MapHub<OrderHub>("/hubs/orders");

app.Run();

static string GetRequiredConfig(IConfiguration configuration, string key)
{
    var value = configuration[key];
    if (string.IsNullOrWhiteSpace(value))
    {
        throw new InvalidOperationException($"Thiếu cấu hình {key}.");
    }

    return value;
}
