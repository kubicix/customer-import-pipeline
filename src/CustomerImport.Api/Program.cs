using CustomerImport.Api;
using CustomerImport.Api.Documentation;
using CustomerImport.Api.Endpoints;
using CustomerImport.Api.Health;
using CustomerImport.Api.Logging;
using CustomerImport.Api.Security;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.AddJsonConsoleLogging();

// The connection string and Jwt:SigningKey come from the environment (ConnectionStrings__Postgres,
// Jwt__SigningKey), never from appsettings.
builder.Services.AddApi(builder.Configuration);

var app = builder.Build();

// Outermost first: headers and the request log see every response, including the ones the exception handler writes.
app.UseSecurityHeaders();
app.UseRequestSummaryLogging();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseApiCors();

app.UseAuthentication();
app.UseAuthorization();

// After authorization: the upload limit is per user, so the caller must be known, and requests without a valid
// token are turned away before they spend anyone's quota.
app.UseRateLimiter();

app.MapAuthEndpoints();
app.MapImportEndpoints();
app.MapImportErrorEndpoints();
app.MapHealthEndpoints();
app.MapApiDocs();

app.Run();

// Lets WebApplicationFactory<Program> reach the entry point from integration tests.
public partial class Program;
