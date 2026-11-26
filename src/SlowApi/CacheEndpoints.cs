using Microsoft.EntityFrameworkCore;
using SlowApi.Data;

namespace SlowApi;

public sealed record TopCustomer(int CustomerId, string Name, int Orders, long TotalCents);

/// <summary>Cause 3: recomputing the same read for every request.</summary>
public static class CacheEndpoints
{
    public const string ReportPolicy = "report";

    // Counts how many times the report query really ran, to tell cache hits from misses.
    private static long computations;
    public static long Computations => Interlocked.Read(ref computations);

    public static void AddReportCache(this IServiceCollection services)
    {
        services.AddOutputCache(options =>
        {
            options.AddPolicy(ReportPolicy, policy => policy
                .Expire(TimeSpan.FromSeconds(10))
                // Only "status" changes the answer: other query string values must not create new entries.
                .SetVaryByQuery("status"));
        });
    }

    /// <summary>Top 10 customers by money spent, optionally for one order status.</summary>
    public static async Task<IResult> TopCustomersAsync(string? status, ShopDb db)
    {
        if (status is not null && !ShopDb.Statuses.Contains(status))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["status"] = [$"status must be one of: {string.Join(", ", ShopDb.Statuses)}."],
            });
        }

        Interlocked.Increment(ref computations);
        IQueryable<Order> orders = db.Orders.AsNoTracking();
        if (status is not null)
        {
            orders = orders.Where(o => o.Status == status);
        }

        var rows = await orders
            .GroupBy(o => o.CustomerId)
            .Select(g => new { CustomerId = g.Key, Orders = g.Count(), TotalCents = g.Sum(o => (long)o.TotalCents) })
            .OrderByDescending(t => t.TotalCents)
            .Take(10)
            .Join(db.Customers, t => t.CustomerId, c => c.Id,
                (t, c) => new { t.CustomerId, c.Name, t.Orders, t.TotalCents })
            .ToListAsync();

        // The join does not keep the order of the top 10, so sort the ten rows again in memory.
        List<TopCustomer> top = [.. rows
            .OrderByDescending(r => r.TotalCents)
            .Select(r => new TopCustomer(r.CustomerId, r.Name, r.Orders, r.TotalCents))];

        return Results.Ok(top);
    }

    public static void MapCacheEndpoints(this WebApplication app)
    {
        // Bad: every request groups 20,000 orders again.
        app.MapGet("/bad/report", TopCustomersAsync);

        // Good: the response is kept in memory for 10 seconds, one entry per status value.
        app.MapGet("/good/report", TopCustomersAsync).CacheOutput(ReportPolicy);
    }
}
