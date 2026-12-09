using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace CustomerImport.Api.Health;

public static class HealthExtensions
{
    public static IServiceCollection AddApiHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>("database")
            .AddCheck<StorageHealthCheck>("storage");
        return services;
    }

    /// <summary>
    /// Live: the process answers (no checks run, so a database outage does not get the container restarted).
    /// Ready: PostgreSQL and the upload folder work. Both are anonymous, because probes carry no token.
    /// </summary>
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/health/ready").AllowAnonymous();
        return app;
    }
}
