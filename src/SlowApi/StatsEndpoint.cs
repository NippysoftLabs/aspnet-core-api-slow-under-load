namespace SlowApi;

/// <summary>Process counters read by the load probe before and after each run.</summary>
public static class StatsEndpoint
{
    public static void MapStatsEndpoint(this WebApplication app)
    {
        app.MapGet("/stats", () => Results.Ok(new
        {
            runtime = Environment.Version.ToString(),
            culture = System.Globalization.CultureInfo.CurrentCulture.Name,
            allocatedBytes = GC.GetTotalAllocatedBytes(),
            gen0 = GC.CollectionCount(0),
            gen1 = GC.CollectionCount(1),
            gen2 = GC.CollectionCount(2),
            threadPoolThreads = ThreadPool.ThreadCount,
            pendingWorkItems = ThreadPool.PendingWorkItemCount,
            reportComputations = CacheEndpoints.Computations,
        }));
    }
}
