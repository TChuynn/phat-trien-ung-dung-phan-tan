using OrderApi.Data;
using OrderApi.Endpoints;
using OrderApi.Messaging;
using Persistence;
using RabbitMQ.Client;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("Thiếu cấu hình ConnectionStrings:Default.");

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

builder.Services.AddPersistence(connectionString);
builder.Services.AddSingleton(rabbitFactory);
builder.Services.AddSingleton<RabbitMqPublisher>();

var app = builder.Build();

await DbInitializer.InitializeAsync(app.Services, app.Logger);

app.MapMenu();
app.MapOrders();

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
