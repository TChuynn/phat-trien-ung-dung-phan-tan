using Microsoft.EntityFrameworkCore;
using Persistence;

namespace OrderApi.Data;

public static class DbInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, ILogger logger)
    {
        const int maxAttempts = 10;
        var delay = TimeSpan.FromSeconds(2);

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                using var scope = services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

                await db.Database.EnsureCreatedAsync();

                if (!await db.MenuItems.AnyAsync())
                {
                    db.MenuItems.AddRange(
                        new MenuItem { Name = "Phở bò tái", Price = 55000m },
                        new MenuItem { Name = "Bún chả Hà Nội", Price = 50000m },
                        new MenuItem { Name = "Cơm tấm sườn bì chả", Price = 60000m },
                        new MenuItem { Name = "Bánh mì thịt nướng", Price = 30000m },
                        new MenuItem { Name = "Cà phê sữa đá", Price = 25000m }
                    );
                    await db.SaveChangesAsync();
                    logger.LogInformation("Đã khởi tạo 5 món ăn mẫu vào cơ sở dữ liệu");
                }

                return;
            }
            catch (Exception ex) when (attempt < maxAttempts)
            {
                logger.LogWarning(
                    ex,
                    "Kết nối PostgreSQL thất bại ở lần thử {Attempt}/{MaxAttempts}, thử lại sau {DelaySeconds} giây",
                    attempt,
                    maxAttempts,
                    delay.TotalSeconds);
                await Task.Delay(delay);
            }
        }
    }
}
