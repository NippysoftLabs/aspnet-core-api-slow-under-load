using Microsoft.EntityFrameworkCore;
using SlowApi.Data;

namespace SlowApi;

public sealed record OrderSummary(int Id, string CustomerName, DateTime CreatedAt, string Status, int TotalCents);

/// <summary>Cause 2: loading full, tracked entities to answer a read-only request.</summary>
public static class QueryEndpoints
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 100;

    /// <summary>Accepts 1 to MaxPageSize; a missing value uses the default.</summary>
    public static bool TryGetPageSize(int? take, out int pageSize)
    {
        pageSize = take ?? DefaultPageSize;
        return pageSize is >= 1 and <= MaxPageSize;
    }

    public static void MapQueryEndpoints(this WebApplication app)
    {
        // Bad: every column of every order and customer is read, and each entity is tracked for changes
        // that will never be saved. The response is the same as the good version.
        app.MapGet("/bad/orders", async (int? take, ShopDb db) =>
        {
            if (!TryGetPageSize(take, out int pageSize))
            {
                return Results.ValidationProblem(PageSizeError());
            }

            List<Order> orders = await db.Orders
                .Include(o => o.Customer)
                .OrderByDescending(o => o.Id)
                .Take(pageSize)
                .ToListAsync();

            return Results.Ok(orders.Select(o =>
                new OrderSummary(o.Id, o.Customer!.Name, o.CreatedAt, o.Status, o.TotalCents)));
        });

        // Good: the SQL selects only the five values the response needs, and nothing is tracked.
        app.MapGet("/good/orders", async (int? take, ShopDb db) =>
        {
            if (!TryGetPageSize(take, out int pageSize))
            {
                return Results.ValidationProblem(PageSizeError());
            }

            List<OrderSummary> orders = await db.Orders
                .AsNoTracking()
                .OrderByDescending(o => o.Id)
                .Take(pageSize)
                .Select(o => new OrderSummary(o.Id, o.Customer!.Name, o.CreatedAt, o.Status, o.TotalCents))
                .ToListAsync();

            return Results.Ok(orders);
        });
    }

    private static Dictionary<string, string[]> PageSizeError() =>
        new() { ["take"] = [$"take must be between 1 and {MaxPageSize}."] };
}
