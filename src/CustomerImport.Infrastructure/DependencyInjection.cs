using CustomerImport.Application.Abstractions;
using CustomerImport.Infrastructure.Importing;
using CustomerImport.Infrastructure.Persistence;
using CustomerImport.Infrastructure.Security;
using CustomerImport.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace CustomerImport.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("Connection string 'ConnectionStrings:Postgres' is not configured.");

        // One data source = one connection pool, shared by EF Core and the raw Npgsql code.
        // Registered through a factory so the container owns it and disposes it on shutdown.
        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
        services.AddDbContext<AppDbContext>((provider, options) => options
            .UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>())
            .UseSnakeCaseNamingConvention());

        // Stateless over the shared data source, so one instance serves every worker loop.
        services.AddSingleton<IImportJobQueue, PostgresImportJobQueue>();
        services.AddSingleton<IImportBatchWriter, PostgresImportBatchWriter>();
        services.AddSingleton<ICsvCustomerReader, CsvHelperCustomerReader>();
        services.AddSingleton<IFileStorage, LocalFileStorage>();

        // Scoped like the DbContext it uses: one per request.
        services.AddScoped<IImportJobRepository, ImportJobRepository>();
        services.AddScoped<IImportErrorStore, ImportErrorStore>();

        // Login. JwtOptions is bound and validated by the Api, the only host that resolves these.
        // TryAdd: the Migrator calls only AddInfrastructure, and Development-mode host validation checks every
        // registration's dependencies; when AddApplication (or a test) already added a TimeProvider, that one stays.
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddSingleton<IPasswordVerifier, IdentityPasswordVerifier>();
        services.AddSingleton<ITokenService, JwtTokenService>();

        return services;
    }
}
