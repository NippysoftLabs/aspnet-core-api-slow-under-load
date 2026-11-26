using System.Collections.Concurrent;
using System.Net.NetworkInformation;

// A stand-in for an external service: answers a small JSON document and counts the TCP connections it sees.
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var connections = new ConcurrentDictionary<string, byte>();
long requests = 0;

app.Use(async (context, next) =>
{
    connections.TryAdd(context.Connection.Id, 0);
    Interlocked.Increment(ref requests);
    await next(context);
});

// Demo:DelayMs makes every answer slow, to show what a client does with a slow dependency.
int delayMs = builder.Configuration.GetValue("Demo:DelayMs", 0);
app.MapGet("/forecast", async () =>
{
    if (delayMs > 0)
    {
        await Task.Delay(delayMs);
    }
    return Results.Ok(new { city = "Example", celsius = 21 });
});

// Distinct connections seen, requests served, and sockets to this port now in TIME_WAIT on this machine.
app.MapGet("/connections", (HttpContext context) =>
{
    int port = context.Connection.LocalPort;
    int timeWait = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
        .Count(c => c.State == TcpState.TimeWait && (c.RemoteEndPoint.Port == port || c.LocalEndPoint.Port == port));
    return Results.Ok(new { distinct = connections.Count, requests = Interlocked.Read(ref requests), timeWait });
});

app.Run();
