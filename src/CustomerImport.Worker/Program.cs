using CustomerImport.Worker;
using Microsoft.AspNetCore.Builder;

// A web host only for /health/live: Azure App Service restarts a container that answers no HTTP request on its port.
var builder = WebApplication.CreateBuilder(args);

// One JSON object per line, UTC timestamps; the scopes carry JobId/JobNumber/Attempt into every job log line.
builder.Logging.AddJsonConsole(o =>
{
    o.UseUtcTimestamp = true;
    o.TimestampFormat = "O";
    o.IncludeScopes = true;
});

// The connection string comes from the environment (ConnectionStrings__Postgres), never from appsettings.
builder.Services.AddImportWorker(builder.Configuration);

var app = builder.Build();
app.MapGet("/health/live", () => "Healthy");
await app.RunAsync();
