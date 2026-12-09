using CustomerImport.Application.Imports;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace CustomerImport.Api.Health;

/// <summary>Healthy when the upload folder exists and a small probe file can be written and deleted in it.</summary>
public sealed class StorageHealthCheck(IOptions<ImportOptions> options) : IHealthCheck
{
    // No try/catch: the health check service turns an exception into an Unhealthy result and logs it.
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var probePath = Path.Combine(Path.GetFullPath(options.Value.StoragePath), $".health-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(probePath, "ok", cancellationToken);
        File.Delete(probePath);
        return HealthCheckResult.Healthy();
    }
}
