using CustomerImport.Domain.Imports;
using CustomerImport.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CustomerImport.Infrastructure.Persistence.Configurations;

internal sealed class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.ToTable("customers");

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).UseIdentityAlwaysColumn();
        builder.Property(c => c.CustomerNo).HasMaxLength(50);
        builder.Property(c => c.NationalId).HasMaxLength(11).IsFixedLength();
        builder.Property(c => c.FirstName).HasMaxLength(100);
        builder.Property(c => c.LastName).HasMaxLength(100);
        builder.Property(c => c.Email).HasMaxLength(254);
        builder.Property(c => c.Phone).HasMaxLength(20);
        builder.Property(c => c.ImportedAt).HasDefaultValueSql("now()");

        builder.HasOne<ImportJob>()
            .WithMany()
            .HasForeignKey(c => c.ImportJobId)
            .OnDelete(DeleteBehavior.NoAction);

        // These two unique indexes are the only duplicate arbiter: INSERT ... ON CONFLICT DO NOTHING relies on them.
        // On purpose there is no other index; each one would slow down every 1M-row load.
        builder.HasIndex(c => c.CustomerNo).IsUnique().HasDatabaseName("ux_customers_customer_no");
        builder.HasIndex(c => c.NationalId).IsUnique().HasDatabaseName("ux_customers_national_id");
    }
}
