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
    /// <summary>Largest forecast body accepted: 1 MB. The real answer is about 30 bytes.</summary>
    public const int MaxForecastBytes = 1024 * 1024;

    /// <summary>Time for the whole call, from sending the request to the last byte of the body.</summary>
    public static readonly TimeSpan ForecastBudget = TimeSpan.FromSeconds(5);

    public static void AddForecastClient(this IServiceCollection services, IConfiguration configuration)
    {
        var baseAddress = new Uri(configuration["Downstream:BaseUrl"] ?? "http://127.0.0.1:5302");

        services.AddHttpClient<ForecastClient>(client =>
            {
                client.BaseAddress = baseAddress;
                // GetStringAsync keeps the whole body in memory; without this cap it accepts up to 2 GB.
                client.MaxResponseContentBufferSize = MaxForecastBytes;
            })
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
        app.MapGet("/good/forecast", async (ForecastClient forecast, CancellationToken requestAborted) =>
        {
            // The handler's timeouts end when the response headers arrive. A body that arrives slowly
            // needs its own limit, so one token covers the whole call, body included.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
            budget.CancelAfter(ForecastBudget);
            try
            {
                return Results.Content(await forecast.GetForecastAsync(budget.Token), "application/json");
            }
            // Time ran out: our 5 s token, or a timeout of the resilience handler. 504 Gateway Timeout.
            catch (Exception ex) when ((ex is OperationCanceledException && !requestAborted.IsCancellationRequested)
                || ex is TimeoutException or Polly.Timeout.TimeoutRejectedException)
            {
                return Results.Problem("The forecast service did not answer in time.", statusCode: StatusCodes.Status504GatewayTimeout);
            }
            // The service failed, refused the connection, sent an error or a body over the cap,
            // or the circuit is open. 502 Bad Gateway.
            catch (Exception ex) when (ex is HttpRequestException or Polly.CircuitBreaker.BrokenCircuitException)
            {
                return Results.Problem("The forecast service is not available.", statusCode: StatusCodes.Status502BadGateway);
            }
        });
    }
}
