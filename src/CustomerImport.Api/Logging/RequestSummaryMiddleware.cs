using CustomerImport.Infrastructure.Security;

namespace CustomerImport.Api.Logging;

/// <summary>
/// Writes one log line per request: method, path, status, duration and the user id when there is one. It never
/// reads the query string, the headers (so no Authorization header) or the body, so none of them can reach the log.
/// </summary>
public sealed partial class RequestSummaryMiddleware(
    RequestDelegate next, ILogger<RequestSummaryMiddleware> logger, TimeProvider clock)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var started = clock.GetTimestamp();
        try
        {
            await next(context);
        }
        finally
        {
            // Read after the pipeline ran: authentication has filled in context.User by then.
            var elapsedMs = clock.GetElapsedTime(started).TotalMilliseconds;
            var userId = context.User.FindFirst(JwtTokenService.SubjectClaim)?.Value ?? "anonymous";
            LogRequest(context.Request.Method, context.Request.Path, context.Response.StatusCode, elapsedMs, userId);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "HTTP {Method} {Path} responded {StatusCode} in {ElapsedMs:0.0} ms (user {UserId})")]
    private partial void LogRequest(string method, PathString path, int statusCode, double elapsedMs, string userId);
}
