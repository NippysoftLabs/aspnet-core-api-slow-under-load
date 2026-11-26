using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

// Closed-loop load: N workers each send a request, wait for the answer, and send the next one.
// Usage: run <label> <url> <workers> <seconds> [maxRequests] [statsUrl]
//   seconds:     length of the measured run, after a 2 s warm-up that is not counted.
//   maxRequests: stop after this many requests in total (0 = no limit; the warm-up is skipped).
//   statsUrl:    the app's /stats endpoint, read before and after the measured run.
if (args.Length < 5 || args[0] != "run")
{
    Console.Error.WriteLine("Usage: run <label> <url> <workers> <seconds> [maxRequests] [statsUrl]");
    return 2;
}

string label = args[1];
var url = new Uri(args[2]);
int workers = int.Parse(args[3], CultureInfo.InvariantCulture);
int seconds = int.Parse(args[4], CultureInfo.InvariantCulture);
int maxRequests = args.Length > 5 ? int.Parse(args[5], CultureInfo.InvariantCulture) : 0;
Uri? statsUrl = args.Length > 6 ? new Uri(args[6]) : null;

using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = workers })
{
    Timeout = TimeSpan.FromSeconds(30),
};

if (maxRequests == 0)
{
    await RunAsync(TimeSpan.FromSeconds(2), 0, record: false);
}

JsonElement? before = statsUrl is null ? null : await ReadStatsAsync(statsUrl);
Result result = await RunAsync(TimeSpan.FromSeconds(seconds), maxRequests, record: true);
JsonElement? after = statsUrl is null ? null : await ReadStatsAsync(statsUrl);

double[] sorted = [.. result.Latencies.Order()];
string line = string.Create(CultureInfo.InvariantCulture,
    $"{label}: requests={result.Total} ok={result.Ok} failed={result.Total - result.Ok} " +
    $"rps={result.Total / result.Elapsed.TotalSeconds:F0} " +
    $"p50={Percentile(sorted, 0.50):F1}ms p95={Percentile(sorted, 0.95):F1}ms p99={Percentile(sorted, 0.99):F1}ms " +
    $"max={(sorted.Length > 0 ? sorted[^1] : 0):F1}ms bytes/resp={(result.Ok > 0 ? result.Bytes / result.Ok : 0)}");
if (before is { } b && after is { } a)
{
    long allocated = a.GetProperty("allocatedBytes").GetInt64() - b.GetProperty("allocatedBytes").GetInt64();
    line += string.Create(CultureInfo.InvariantCulture,
        $" alloc/req={(result.Total > 0 ? allocated / result.Total / 1024.0 : 0):F1}KB" +
        $" gc0={Delta(a, b, "gen0")} gc1={Delta(a, b, "gen1")} gc2={Delta(a, b, "gen2")}" +
        $" threads={b.GetProperty("threadPoolThreads").GetInt32()}->{a.GetProperty("threadPoolThreads").GetInt32()}" +
        $" reportRuns={Delta(a, b, "reportComputations")}");
}
if (result.Errors.Count > 0)
{
    line += " errors=" + string.Join(",", result.Errors.Select(e => $"{e.Key}x{e.Value}"));
}
Console.WriteLine(line);
return 0;

async Task<Result> RunAsync(TimeSpan duration, int limit, bool record)
{
    var result = new Result();
    var stopwatch = Stopwatch.StartNew();
    int started = 0;

    async Task WorkerAsync()
    {
        while (stopwatch.Elapsed < duration)
        {
            if (limit > 0 && Interlocked.Increment(ref started) > limit)
            {
                return;
            }
            long start = Stopwatch.GetTimestamp();
            string outcome;
            long bytes = 0;
            try
            {
                using HttpResponseMessage response = await http.GetAsync(url);
                byte[] body = await response.Content.ReadAsByteArrayAsync();
                bytes = body.Length;
                outcome = ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                outcome = ex.GetType().Name;
            }
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (record)
            {
                result.Add(outcome, ms, bytes);
            }
        }
    }

    await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => Task.Run(WorkerAsync)));
    result.Elapsed = stopwatch.Elapsed;
    return result;
}

async Task<JsonElement> ReadStatsAsync(Uri stats)
{
    using var client = new HttpClient();
    return JsonDocument.Parse(await client.GetStringAsync(stats)).RootElement.Clone();
}

static long Delta(JsonElement after, JsonElement before, string name) =>
    after.GetProperty(name).GetInt64() - before.GetProperty(name).GetInt64();

static double Percentile(double[] sorted, double p) =>
    sorted.Length == 0 ? 0 : sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(p * sorted.Length) - 1)];

sealed class Result
{
    private readonly Lock gate = new();
    public List<double> Latencies { get; } = [];
    public Dictionary<string, int> Errors { get; } = [];
    public int Total { get; private set; }
    public int Ok { get; private set; }
    public long Bytes { get; private set; }
    public TimeSpan Elapsed { get; set; }

    public void Add(string outcome, double ms, long bytes)
    {
        lock (gate)
        {
            Total++;
            Latencies.Add(ms);
            if (outcome == "200")
            {
                Ok++;
                Bytes += bytes;
            }
            else
            {
                Errors[outcome] = Errors.GetValueOrDefault(outcome) + 1;
            }
        }
    }
}
