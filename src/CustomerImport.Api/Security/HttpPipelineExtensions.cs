namespace CustomerImport.Api.Security;

/// <summary>Response headers and cross-origin access: small pipeline steps that need no class of their own.</summary>
public static class HttpPipelineExtensions
{
    private const string AllowedOriginsKey = "Cors:AllowedOrigins";

    /// <summary>Tells browsers to trust the declared Content-Type (the CSV export must not be sniffed as HTML).</summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            // Set when the response starts, because the exception handler clears the headers it finds.
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.XContentTypeOptions = "nosniff";
                return Task.CompletedTask;
            });
            return next(context);
        });

    /// <summary>Browser access only from the origins listed in Cors:AllowedOrigins; an empty list adds no policy at all.</summary>
    public static IServiceCollection AddApiCors(this IServiceCollection services, IConfiguration configuration)
    {
        var origins = AllowedOrigins(configuration);
        if (origins.Length > 0)
        {
            services.AddCors(options => options.AddDefaultPolicy(
                policy => policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod()));
        }

        return services;
    }

    public static IApplicationBuilder UseApiCors(this WebApplication app) =>
        AllowedOrigins(app.Configuration).Length > 0 ? app.UseCors() : app;

    private static string[] AllowedOrigins(IConfiguration configuration) =>
        configuration.GetSection(AllowedOriginsKey).Get<string[]>() ?? [];
}
