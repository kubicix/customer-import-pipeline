using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace CustomerImport.Api.Health;

/// <summary>Healthy when a pooled connection can be opened and answers a trivial query.</summary>
public sealed class DatabaseHealthCheck(NpgsqlDataSource dataSource) : IHealthCheck
{
    // No try/catch: the health check service turns an exception into an Unhealthy result and logs it.
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT 1", connection);
        await command.ExecuteScalarAsync(cancellationToken);
        return HealthCheckResult.Healthy();
    }
}
