using System.Collections.Concurrent;
using System.Net.NetworkInformation;
using System.Text;

// A stand-in for an external service: answers a small JSON document and counts the TCP connections
// that ask for /forecast. Requests to /connections (the counter itself) are not counted.
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var connections = new ConcurrentDictionary<string, byte>();
long requests = 0;

// Demo settings, to show what a client does with a bad dependency:
//   Demo:DelayMs      waits before sending anything (slow headers);
//   Demo:ByteDelayMs  sends the headers at once, then the body one byte at a time (slow body);
//   Demo:BodyBytes    sends a body of this many bytes (huge body).
int delayMs = builder.Configuration.GetValue("Demo:DelayMs", 0);
int byteDelayMs = builder.Configuration.GetValue("Demo:ByteDelayMs", 0);
long bodyBytes = builder.Configuration.GetValue("Demo:BodyBytes", 0L);

byte[] forecast = Encoding.UTF8.GetBytes("{\"city\":\"Example\",\"celsius\":21}");

app.MapGet("/forecast", async (HttpContext context) =>
{
    connections.TryAdd(context.Connection.Id, 0);
    Interlocked.Increment(ref requests);

    if (delayMs > 0)
    {
        await Task.Delay(delayMs, context.RequestAborted);
    }

    context.Response.ContentType = "application/json";
    if (byteDelayMs > 0)
    {
        await context.Response.StartAsync(context.RequestAborted);
        foreach (byte b in forecast)
        {
            await context.Response.Body.WriteAsync(new[] { b }, context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            await Task.Delay(byteDelayMs, context.RequestAborted);
        }
        return;
    }

    if (bodyBytes > 0)
    {
        byte[] chunk = new byte[64 * 1024];
        Array.Fill(chunk, (byte)'x');
        for (long sent = 0; sent < bodyBytes; sent += chunk.Length)
        {
            int size = (int)Math.Min(chunk.Length, bodyBytes - sent);
            await context.Response.Body.WriteAsync(chunk.AsMemory(0, size), context.RequestAborted);
        }
        return;
    }

    await context.Response.Body.WriteAsync(forecast, context.RequestAborted);
});

// Distinct connections and requests seen on /forecast, and sockets to this port now in TIME_WAIT on this machine.
app.MapGet("/connections", (HttpContext context) =>
{
    int port = context.Connection.LocalPort;
    int timeWait = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
        .Count(c => c.State == TcpState.TimeWait && (c.RemoteEndPoint.Port == port || c.LocalEndPoint.Port == port));
    return Results.Ok(new { distinct = connections.Count, requests = Interlocked.Read(ref requests), timeWait });
});

app.Run();
