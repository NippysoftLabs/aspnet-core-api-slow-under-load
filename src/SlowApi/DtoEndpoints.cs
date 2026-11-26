using Microsoft.EntityFrameworkCore;
using SlowApi.Data;

namespace SlowApi;

/// <summary>Cause 5: sending the database entity instead of a response model (DTO).</summary>
public static class DtoEndpoints
{
    public static void MapDtoEndpoints(this WebApplication app)
    {
        // Bad: the entity goes out as it is, with every column: long notes, the shipping address
        // and the internal cost. The client downloads and parses fields it never shows.
        app.MapGet("/bad/order-entities", async (int? take, ShopDb db) =>
        {
            if (!QueryEndpoints.TryGetPageSize(take, out int pageSize))
            {
                return Results.BadRequest();
            }

            List<Order> orders = await db.Orders.AsNoTracking()
                .OrderByDescending(o => o.Id).Take(pageSize).ToListAsync();
            return Results.Ok(orders);
        });

        // Bad, and broken: with the customer loaded, customer.Orders points back to the order.
        // System.Text.Json stops at the cycle and the request fails with 500.
        app.MapGet("/bad/customers/{id:int}", async (int id, ShopDb db) =>
        {
            Customer? customer = await db.Customers.Include(c => c.Orders).FirstOrDefaultAsync(c => c.Id == id);
            return customer is null ? Results.NotFound() : Results.Ok(customer);
        });

        // Good: the response model lists exactly what the client may see. /good/orders is the list version.
        app.MapGet("/good/customers/{id:int}", async (int id, ShopDb db) =>
        {
            var customer = await db.Customers.AsNoTracking()
                .Where(c => c.Id == id)
                .Select(c => new
                {
                    c.Id,
                    c.Name,
                    Orders = c.Orders.OrderByDescending(o => o.Id).Take(10)
                        .Select(o => new { o.Id, o.CreatedAt, o.Status, o.TotalCents }),
                })
                .FirstOrDefaultAsync();
            return customer is null ? Results.NotFound() : Results.Ok(customer);
        });
    }
}
