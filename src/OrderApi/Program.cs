using Microsoft.EntityFrameworkCore;
using OrderApi.Data;
using OrderApi.Endpoints;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("Thiếu cấu hình ConnectionStrings:Default.");

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(connectionString));

var app = builder.Build();

await DbInitializer.InitializeAsync(app.Services, app.Logger);

app.MapMenu();
app.MapOrders();

app.Run();
