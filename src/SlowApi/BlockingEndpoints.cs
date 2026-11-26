namespace SlowApi;

/// <summary>Cause 1: blocking on asynchronous work.</summary>
public static class BlockingEndpoints
{
    // Stands in for a database or HTTP call that takes 50 ms and does not need a thread while it waits.
    public static async Task<int> SlowDependencyAsync()
    {
        await Task.Delay(50);
        return 42;
    }

    public static void MapBlockingEndpoints(this WebApplication app)
    {
        // Bad: .Result holds a thread pool thread for the whole 50 ms wait.
        app.MapGet("/bad/blocking", () => Results.Ok(new { value = SlowDependencyAsync().Result }));

        // Good: await gives the thread back to the pool while the call is pending.
        app.MapGet("/good/blocking", async () => Results.Ok(new { value = await SlowDependencyAsync() }));
    }
}
