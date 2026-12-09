namespace CustomerImport.Api.Logging;

public static class LoggingExtensions
{
    /// <summary>One JSON object per line on the console, UTC timestamps, with the scopes (trace id and the like).</summary>
    public static ILoggingBuilder AddJsonConsoleLogging(this ILoggingBuilder logging) =>
        logging.AddJsonConsole(options =>
        {
            options.IncludeScopes = true;
            options.UseUtcTimestamp = true;
            options.TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
        });

    public static IApplicationBuilder UseRequestSummaryLogging(this IApplicationBuilder app) =>
        app.UseMiddleware<RequestSummaryMiddleware>();
}
