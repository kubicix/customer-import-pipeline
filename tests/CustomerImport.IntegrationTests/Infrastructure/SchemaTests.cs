using CustomerImport.Domain.Imports;
using CustomerImport.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CustomerImport.IntegrationTests.Infrastructure;

[Collection("postgres")]
public sealed class SchemaTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string UniqueViolation = "23505";
    private const string CheckViolation = "23514";

    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Migrations_apply_cleanly_and_model_has_no_pending_changes()
    {
        await using var context = fixture.CreateDbContext();

        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.False(context.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task Customers_reject_duplicate_customer_no_and_national_id()
    {
        var jobId = await CreateJobAsync();
        await InsertCustomerAsync(jobId, customerNo: "C-1", nationalId: "10000000146", rowNumber: 2);

        var sameCustomerNo = await Assert.ThrowsAsync<PostgresException>(
            () => InsertCustomerAsync(jobId, customerNo: "C-1", nationalId: "11111111110", rowNumber: 3));
        var sameNationalId = await Assert.ThrowsAsync<PostgresException>(
            () => InsertCustomerAsync(jobId, customerNo: "C-2", nationalId: "10000000146", rowNumber: 4));

        Assert.Equal(UniqueViolation, sameCustomerNo.SqlState);
        Assert.Equal("ux_customers_customer_no", sameCustomerNo.ConstraintName);
        Assert.Equal(UniqueViolation, sameNationalId.SqlState);
        Assert.Equal("ux_customers_national_id", sameNationalId.ConstraintName);
    }

    [Fact]
    public async Task Counter_invariant_is_enforced_by_check_constraint()
    {
        var userId = await fixture.SeedUserAsync(Roles.Operator);
        await using var command = fixture.DataSource.CreateCommand(
            """
            INSERT INTO import_jobs (id, job_number, original_file_name, stored_file_name, file_size_bytes,
                                     content_sha256, status, processed_rows, success_rows, uploaded_by, uploaded_at)
            VALUES ($1, 'IMP-20261130-000001', 'customers.csv', 'stored.csv', 10,
                    repeat('a', 64), 'Processing', 5, 1, $2, now())
            """);
        command.Parameters.AddWithValue(Guid.CreateVersion7());
        command.Parameters.AddWithValue(userId);

        var exception = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());

        Assert.Equal(CheckViolation, exception.SqlState);
        Assert.Equal("ck_import_jobs_counters", exception.ConstraintName);
    }

    [Fact]
    public async Task Queue_index_is_partial_on_active_statuses()
    {
        await using var command = fixture.DataSource.CreateCommand(
            "SELECT indexdef FROM pg_indexes WHERE indexname = 'ix_import_jobs_queue'");

        var indexDefinition = (string?)await command.ExecuteScalarAsync();

        Assert.NotNull(indexDefinition);
        Assert.Contains("WHERE", indexDefinition, StringComparison.Ordinal);
        Assert.Contains("Pending", indexDefinition, StringComparison.Ordinal);
    }

    private async Task<Guid> CreateJobAsync()
    {
        var userId = await fixture.SeedUserAsync(Roles.Operator);
        var job = ImportJob.Create(
            Guid.CreateVersion7(),
            "IMP-20261130-000001",
            "customers.csv",
            "stored.csv",
            fileSizeBytes: 10,
            contentSha256: new string('a', 64),
            userId,
            DateTimeOffset.UtcNow);

        await using var context = fixture.CreateDbContext();
        context.ImportJobs.Add(job);
        await context.SaveChangesAsync();
        return job.Id;
    }

    private async Task InsertCustomerAsync(Guid jobId, string customerNo, string nationalId, int rowNumber)
    {
        await using var command = fixture.DataSource.CreateCommand(
            """
            INSERT INTO customers (customer_no, national_id, first_name, last_name, email, phone,
                                   birth_date, registered_at, import_job_id, source_row_number)
            VALUES ($1, $2, 'Ayse', 'Yilmaz', 'ayse@example.com', '+905321234567',
                    DATE '1990-01-01', now(), $3, $4)
            """);
        command.Parameters.AddWithValue(customerNo);
        command.Parameters.AddWithValue(nationalId);
        command.Parameters.AddWithValue(jobId);
        command.Parameters.AddWithValue(rowNumber);
        await command.ExecuteNonQueryAsync();
    }
}
