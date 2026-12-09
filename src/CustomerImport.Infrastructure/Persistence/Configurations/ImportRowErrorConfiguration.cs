using CustomerImport.Domain.Imports;
using CustomerImport.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CustomerImport.Infrastructure.Persistence.Configurations;

internal sealed class ImportRowErrorConfiguration : IEntityTypeConfiguration<ImportRowError>
{
    public void Configure(EntityTypeBuilder<ImportRowError> builder)
    {
        builder.ToTable("import_row_errors", table => table.HasCheckConstraint(
            "ck_import_row_errors_error_type", "error_type IN ('Validation','Duplicate')"));

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).UseIdentityAlwaysColumn();
        builder.Property(e => e.ErrorType).HasConversion<string>().HasMaxLength(12);

        builder.HasOne<ImportJob>()
            .WithMany()
            .HasForeignKey(e => e.JobId)
            .OnDelete(DeleteBehavior.Cascade);

        // One index serves keyset paging, the sliced export read (same keyset query) and "a row is never stored twice".
        builder.HasIndex(e => new { e.JobId, e.RowNumber })
            .IsUnique()
            .HasDatabaseName("ux_import_row_errors_job_row");
    }
}
