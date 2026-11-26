using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using SlowApi;

namespace SlowApi.Tests;

/// <summary>Starts the API once, with its own SQLite file and a fake downstream service.</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public string DbPath { get; } = Path.Combine(Path.GetTempPath(), $"slow-api-tests-{Guid.NewGuid():N}.db");
    public FakeDownstream Downstream { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Data:Path", DbPath);
        builder.UseSetting("Downstream:BaseUrl", "http://downstream.test");
        builder.ConfigureServices(services =>
            services.AddHttpClient<ForecastClient>().ConfigurePrimaryHttpMessageHandler(() => Downstream));
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(DbPath);
    }
}

/// <summary>Answers like the forecast service, or fails, and counts the calls it receives.</summary>
public enum DownstreamBody { Normal, SlowHeaders, SlowBody, Huge }

public sealed class FakeDownstream : HttpMessageHandler
{
    private int calls;
    public int Calls => Volatile.Read(ref calls);
    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
    public DownstreamBody Body { get; set; } = DownstreamBody.Normal;

    public void Reset(HttpStatusCode status, DownstreamBody body = DownstreamBody.Normal)
    {
        Status = status;
        Body = body;
        Interlocked.Exchange(ref calls, 0);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref calls);
        if (Body == DownstreamBody.SlowHeaders)
        {
            // Nothing arrives for 3 s: longer than the 2 s per attempt.
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
        }
        HttpContent content = Body switch
        {
            DownstreamBody.SlowBody => new StreamContent(new SlowStream("{\"celsius\":21}"u8.ToArray(), TimeSpan.FromMilliseconds(500))),
            DownstreamBody.Huge => new ByteArrayContent(new byte[2 * 1024 * 1024]),
            _ => new StringContent("{\"celsius\":21}"),
        };
        return new HttpResponseMessage(Status) { Content = content };
    }
}

/// <summary>A body that arrives one byte at a time, after the headers, read like a network stream.</summary>
public sealed class SlowStream(byte[] bytes, TimeSpan delayPerByte) : Stream
{
    private int position;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (position >= bytes.Length || buffer.Length == 0)
        {
            return 0;
        }
        await Task.Delay(delayPerByte, cancellationToken);
        buffer.Span[0] = bytes[position++];
        return 1;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => position; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

[CollectionDefinition(nameof(ApiCollection))]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>;

[Collection(nameof(ApiCollection))]
public sealed class ApiTests(ApiFactory factory)
{
    private readonly HttpClient client = factory.CreateClient();
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("101")]
    [InlineData("abc")]
    [InlineData("2147483648")]
    public async Task Page_size_outside_1_to_100_is_rejected(string take)
    {
        var response = await client.GetAsync($"/good/orders?take={take}", Token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Bad_and_good_orders_return_the_same_json()
    {
        string bad = await client.GetStringAsync("/bad/orders?take=100", Token);
        string good = await client.GetStringAsync("/good/orders?take=100", Token);
        Assert.Equal(bad, good);
    }

    [Fact]
    public async Task Report_cache_ignores_unknown_query_values_but_not_status()
    {
        long before = CacheEndpoints.Computations;
        await client.GetStringAsync("/good/report?status=Delivered", Token);
        await client.GetStringAsync("/good/report?status=Delivered&junk=1", Token);
        await client.GetStringAsync("/good/report?status=Delivered&junk=2", Token);
        Assert.Equal(before + 1, CacheEndpoints.Computations);

        await client.GetStringAsync("/good/report?status=Cancelled", Token);
        Assert.Equal(before + 2, CacheEndpoints.Computations);
    }

    [Fact]
    public async Task Report_with_an_authorization_header_is_not_cached()
    {
        long before = CacheEndpoints.Computations;
        for (int i = 0; i < 3; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/good/report?status=Pending");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "demo");
            (await client.SendAsync(request, Token)).EnsureSuccessStatusCode();
        }
        Assert.Equal(before + 3, CacheEndpoints.Computations);
    }

    [Fact]
    public async Task Returning_the_customer_entity_fails_on_the_reference_cycle()
    {
        var response = await client.GetAsync("/bad/customers/1", Token);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public async Task Entity_exposes_the_internal_cost_and_the_dto_does_not()
    {
        string entity = await client.GetStringAsync("/bad/order-entities?take=1", Token);
        string dto = await client.GetStringAsync("/good/orders?take=1", Token);
        string customer = await client.GetStringAsync("/good/customers/1", Token);
        Assert.Contains("internalCostCents", entity);
        Assert.DoesNotContain("internalCostCents", dto);
        Assert.DoesNotContain("internalCostCents", customer);
        Assert.DoesNotContain("email", customer);
    }

    [Fact]
    public async Task Missing_customer_is_404()
    {
        var response = await client.GetAsync("/good/customers/999999", Token);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task The_three_exports_return_the_same_bytes()
    {
        byte[] bad = await client.GetByteArrayAsync("/bad/export", Token);
        byte[] good = await client.GetByteArrayAsync("/good/export", Token);
        byte[] pooled = await client.GetByteArrayAsync("/good/export-pooled", Token);
        Assert.Equal(bad, good);
        Assert.Equal(good, pooled);
    }

    [Fact]
    public async Task Forecast_client_retries_a_503_twice_then_returns_502()
    {
        factory.Downstream.Reset(HttpStatusCode.ServiceUnavailable);
        try
        {
            var response = await client.GetAsync("/good/forecast", Token);
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            // One call plus two retries; GetStringAsync then throws on the last 503 and the endpoint answers 502.
            Assert.Equal(3, factory.Downstream.Calls);
        }
        finally
        {
            factory.Downstream.Reset(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Forecast_client_does_not_retry_a_400()
    {
        factory.Downstream.Reset(HttpStatusCode.BadRequest);
        try
        {
            var response = await client.GetAsync("/good/forecast", Token);
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            Assert.Equal(1, factory.Downstream.Calls);
        }
        finally
        {
            factory.Downstream.Reset(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Forecast_with_a_slow_body_is_cut_by_the_5_second_budget_with_504()
    {
        // 14 bytes at 500 ms each take 7 s; the resilience timeouts stop at the headers, the budget does not.
        factory.Downstream.Reset(HttpStatusCode.OK, DownstreamBody.SlowBody);
        try
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var response = await client.GetAsync("/good/forecast", Token);
            stopwatch.Stop();
            Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
            Assert.InRange(stopwatch.Elapsed.TotalSeconds, 4.5, 6.5);
        }
        finally
        {
            factory.Downstream.Reset(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Forecast_with_slow_headers_times_out_with_504_after_three_attempts()
    {
        factory.Downstream.Reset(HttpStatusCode.OK, DownstreamBody.SlowHeaders);
        try
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var response = await client.GetAsync("/good/forecast", Token);
            stopwatch.Stop();
            Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
            Assert.Equal(3, factory.Downstream.Calls);
            Assert.InRange(stopwatch.Elapsed.TotalSeconds, 4.5, 6.5);
        }
        finally
        {
            factory.Downstream.Reset(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Forecast_body_over_1_MB_is_rejected_with_502()
    {
        factory.Downstream.Reset(HttpStatusCode.OK, DownstreamBody.Huge);
        try
        {
            var response = await client.GetAsync("/good/forecast", Token);
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            Assert.Equal(1, factory.Downstream.Calls);
        }
        finally
        {
            factory.Downstream.Reset(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Blocking_endpoints_answer_the_same()
    {
        Assert.Equal(await client.GetStringAsync("/bad/blocking", Token), await client.GetStringAsync("/good/blocking", Token));
    }

    [Fact]
    public async Task Stats_reports_the_runtime()
    {
        using var stats = JsonDocument.Parse(await client.GetStringAsync("/stats", Token));
        Assert.Equal(Environment.Version.ToString(), stats.RootElement.GetProperty("runtime").GetString());
    }
}
