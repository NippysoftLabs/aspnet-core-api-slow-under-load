using Microsoft.EntityFrameworkCore;
using SlowApi;
using SlowApi.Data;

var builder = WebApplication.CreateBuilder(args);

// Demo only: runs the app under another culture (for example es-ES) to show culture-dependent output.
if (builder.Configuration["Demo:Culture"] is { Length: > 0 } culture)
{
    System.Globalization.CultureInfo.DefaultThreadCurrentCulture = new System.Globalization.CultureInfo(culture);
}

// One SQLite file per machine, created and seeded on first start.
string dbPath = builder.Configuration["Data:Path"]
    ?? Path.Combine(Path.GetTempPath(), "slow-api-lab.db");
builder.Services.AddDbContextPool<ShopDb>(options => options.UseSqlite($"Data Source={dbPath}"));

builder.Services.AddProblemDetails();
builder.Services.AddReportCache();
builder.Services.AddForecastClient(builder.Configuration);

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    ShopDb.EnsureSeeded(scope.ServiceProvider.GetRequiredService<ShopDb>());
}

app.UseOutputCache();

app.MapBlockingEndpoints();
app.MapQueryEndpoints();
app.MapCacheEndpoints();
app.MapHttpClientEndpoints();
app.MapDtoEndpoints();
app.MapAllocationEndpoints();
app.MapStatsEndpoint();

app.Run();

// Lets the tests start the app with WebApplicationFactory<Program>.
public partial class Program;
