using Microsoft.Extensions.Http.Resilience;

namespace SlowApi;

/// <summary>Typed client for the downstream forecast service, created by IHttpClientFactory.</summary>
public sealed class ForecastClient(HttpClient http)
{
    public Task<string> GetForecastAsync(CancellationToken cancellationToken) =>
        http.GetStringAsync("/forecast", cancellationToken);
}

/// <summary>Cause 4: a new HttpClient for every call.</summary>
public static class HttpClientEndpoints
{
    public static void AddForecastClient(this IServiceCollection services, IConfiguration configuration)
    {
        var baseAddress = new Uri(configuration["Downstream:BaseUrl"] ?? "http://127.0.0.1:5302");

        services.AddHttpClient<ForecastClient>(client => client.BaseAddress = baseAddress)
            .AddStandardResilienceHandler(options =>
            {
                // The downstream service runs on the same machine and answers in milliseconds,
                // so the demo uses shorter limits than the defaults (10 s per attempt, 30 s in total).
                options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(2);
                options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(5);
                options.Retry.MaxRetryAttempts = 2;
                options.Retry.Delay = TimeSpan.FromMilliseconds(100);
                // Retries only for GET, HEAD and other safe methods: a retried POST can run twice.
                options.Retry.DisableForUnsafeHttpMethods();
            });
    }

    public static void MapHttpClientEndpoints(this WebApplication app)
    {
        string downstream = app.Configuration["Downstream:BaseUrl"] ?? "http://127.0.0.1:5302";

        // Bad: each request opens a new TCP connection and closes it when the client is disposed.
        // The closed connection stays in TIME_WAIT and keeps its local port for a while.
        app.MapGet("/bad/forecast", async (CancellationToken cancellationToken) =>
        {
            using var client = new HttpClient();
            string json = await client.GetStringAsync(downstream + "/forecast", cancellationToken);
            return Results.Content(json, "application/json");
        });

        // Good: the factory reuses pooled connections, and the resilience handler adds timeouts and retries.
        app.MapGet("/good/forecast", async (ForecastClient forecast, CancellationToken cancellationToken) =>
        {
            try
            {
                return Results.Content(await forecast.GetForecastAsync(cancellationToken), "application/json");
            }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException
                or Polly.Timeout.TimeoutRejectedException or Polly.CircuitBreaker.BrokenCircuitException)
            {
                return Results.Problem("The forecast service is not available.", statusCode: StatusCodes.Status502BadGateway);
            }
        });
    }
}
