using CustomerImport.Domain.Users;
using CustomerImport.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace CustomerImport.IntegrationTests.Infrastructure;

/// <summary>
/// One throwaway PostgreSQL container per test run. The schema is created by the real EF migrations,
/// so every integration test runs against exactly what the Migrator deploys.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public NpgsqlDataSource DataSource { get; private set; } = null!;

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        DataSource = NpgsqlDataSource.Create(ConnectionString);

        await using var context = CreateDbContext();
        await context.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (DataSource is not null)
        {
            await DataSource.DisposeAsync();
        }

        await _container.DisposeAsync();
    }

    public AppDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(DataSource)
            .UseSnakeCaseNamingConvention()
            .Options;

        return new AppDbContext(options);
    }

    /// <summary>Empties every import table between tests. Users are kept because tests seed their own.</summary>
    public async Task ResetAsync()
    {
        await using var command = DataSource.CreateCommand(
            "TRUNCATE customers, import_row_errors, import_jobs RESTART IDENTITY CASCADE");
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Creates a user with a unique name. The hash is a dummy value; no test logs in with it.</summary>
    public async Task<Guid> SeedUserAsync(string role)
    {
        var user = User.Create(
            Guid.CreateVersion7(),
            $"{role}-{Guid.NewGuid():N}",
            "test-password-hash",
            role,
            DateTimeOffset.UtcNow);

        await using var context = CreateDbContext();
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user.Id;
    }
}

[CollectionDefinition("postgres")]
public sealed class PostgresCollectionDefinition : ICollectionFixture<PostgresFixture>;
