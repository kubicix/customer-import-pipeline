using CustomerImport.Domain.Imports;
using CustomerImport.Domain.Users;
using CustomerImport.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace CustomerImport.Infrastructure.Persistence;

/// <summary>
/// EF Core is used for migrations and the read side only. The import hot path writes with raw Npgsql COPY.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public const string JobNumberSequence = "import_job_number_seq";

    public DbSet<ImportJob> ImportJobs => Set<ImportJob>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<ImportRowError> ImportRowErrors => Set<ImportRowError>();
    public DbSet<User> Users => Set<User>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // EF adds an index to every foreign key by default. Every index here is declared on purpose instead:
        // an extra index on customers.import_job_id would slow down each 1M-row load for a query nobody runs.
        configurationBuilder.Conventions.Remove<ForeignKeyIndexConvention>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasSequence<long>(JobNumberSequence);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
