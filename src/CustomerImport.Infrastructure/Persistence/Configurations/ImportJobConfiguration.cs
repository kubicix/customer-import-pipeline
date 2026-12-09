using CustomerImport.Domain.Imports;
using CustomerImport.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CustomerImport.Infrastructure.Persistence.Configurations;

internal sealed class ImportJobConfiguration : IEntityTypeConfiguration<ImportJob>
{
    public void Configure(EntityTypeBuilder<ImportJob> builder)
    {
        builder.ToTable("import_jobs", table =>
        {
            table.HasCheckConstraint(
                "ck_import_jobs_status",
                "status IN ('Pending','Processing','Completed','PartiallyCompleted','Failed')");

            // Every counter update must change all four counters in one statement, or this check fails.
            table.HasCheckConstraint(
                "ck_import_jobs_counters",
                "processed_rows = success_rows + failed_rows + duplicate_rows");
        });

        builder.HasKey(j => j.Id);

        // The application creates the id (Guid.CreateVersion7: time-ordered, so new rows land at the end of the index).
        builder.Property(j => j.Id).ValueGeneratedNever();
        builder.Property(j => j.JobNumber).HasMaxLength(24);
        builder.Property(j => j.OriginalFileName).HasMaxLength(255);
        builder.Property(j => j.StoredFileName).HasMaxLength(64);
        builder.Property(j => j.ContentSha256).HasMaxLength(64).IsFixedLength();
        builder.Property(j => j.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(j => j.ProcessedRows).HasDefaultValue(0);
        builder.Property(j => j.SuccessRows).HasDefaultValue(0);
        builder.Property(j => j.FailedRows).HasDefaultValue(0);
        builder.Property(j => j.DuplicateRows).HasDefaultValue(0);

        // 1 = the header row: no data record has been committed yet.
        builder.Property(j => j.LastCommittedRow).HasDefaultValue(1);
        builder.Property(j => j.FailureCode).HasMaxLength(40);
        builder.Property(j => j.AttemptCount).HasDefaultValue(0);
        builder.Property(j => j.LockedBy).HasMaxLength(100);

        builder.Ignore(j => j.ProgressPercent);
        builder.Ignore(j => j.IsTerminal);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(j => j.UploadedBy)
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasIndex(j => j.JobNumber).IsUnique().HasDatabaseName("ux_import_jobs_job_number");

        // Two indexes share the uploaded_at column, so each gets its own model name (the second argument);
        // without it EF would merge them into one index. HasDatabaseName keeps the snake_case convention off the name.

        // Partial index: the worker's queue scan only ever sees active jobs, so it stays small as history grows.
        builder.HasIndex(j => j.UploadedAt, "ix_import_jobs_queue")
            .HasDatabaseName("ix_import_jobs_queue")
            .HasFilter("status IN ('Pending','Processing')");

        // Operator list: own jobs, newest first.
        builder.HasIndex(j => new { j.UploadedBy, j.UploadedAt }, "ix_import_jobs_owner")
            .HasDatabaseName("ix_import_jobs_owner")
            .IsDescending(false, true);

        // Admin list: all jobs, newest first.
        builder.HasIndex(j => j.UploadedAt, "ix_import_jobs_uploaded")
            .HasDatabaseName("ix_import_jobs_uploaded")
            .IsDescending(true);
    }
}
