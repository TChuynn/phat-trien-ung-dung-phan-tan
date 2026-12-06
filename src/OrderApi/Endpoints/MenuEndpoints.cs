using Microsoft.EntityFrameworkCore;
using OrderApi.Contracts;
using OrderApi.Data;

namespace OrderApi.Endpoints;

public static class MenuEndpoints
{
    public static IEndpointRouteBuilder MapMenu(this IEndpointRouteBuilder app)
    {
        app.MapGet("/menu", async (AppDbContext db) =>
        {
            var items = await db.MenuItems
                .AsNoTracking()
                .OrderBy(m => m.Id)
                .Select(m => new MenuItemDto(m.Id, m.Name, m.Price))
                .ToListAsync();

            return Results.Ok(items);
        });

        return app;
    }
}
