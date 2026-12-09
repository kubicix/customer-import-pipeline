using CustomerImport.Worker;

var builder = Host.CreateApplicationBuilder(args);

// One JSON object per line, UTC timestamps; the scopes carry JobId/JobNumber/Attempt into every job log line.
builder.Logging.AddJsonConsole(o =>
{
    o.UseUtcTimestamp = true;
    o.TimestampFormat = "O";
    o.IncludeScopes = true;
});

// The connection string comes from the environment (ConnectionStrings__Postgres), never from appsettings.
builder.Services.AddImportWorker(builder.Configuration);

var host = builder.Build();
await host.RunAsync();
