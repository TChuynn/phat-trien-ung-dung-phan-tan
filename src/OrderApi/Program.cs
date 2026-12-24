using OrderApi.Data;
using OrderApi.Endpoints;
using Persistence;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("Thiếu cấu hình ConnectionStrings:Default.");

builder.Services.AddPersistence(connectionString);

var app = builder.Build();

await DbInitializer.InitializeAsync(app.Services, app.Logger);

app.MapMenu();
app.MapOrders();

app.Run();
