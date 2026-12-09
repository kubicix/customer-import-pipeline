using CustomerImport.Application;
using CustomerImport.Application.Imports;
using CustomerImport.Infrastructure;

namespace CustomerImport.Worker;

/// <summary>
/// The worker's whole composition in one place, so Program.cs and the integration tests build the same host.
/// </summary>
public static class WorkerServiceCollectionExtensions
{
    public static IServiceCollection AddImportWorker(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddApplication();
        services.AddInfrastructure(configuration);

        // ValidateOnStart: a bad value stops the host at startup instead of failing the first job.
        services.AddOptions<ImportOptions>()
            .Bind(configuration.GetSection(ImportOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(
                o => o.LeaseDuration > TimeSpan.Zero && o.PollInterval > TimeSpan.Zero,
                "Import:LeaseDuration and Import:PollInterval must be positive.")
            .ValidateOnStart();

        // On shutdown a running job is released at its next await; 30 s leaves room for an in-flight batch commit.
        services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(30));
        services.AddHostedService<ImportWorker>();

        return services;
    }
}
