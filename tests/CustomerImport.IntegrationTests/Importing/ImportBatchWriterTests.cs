using CustomerImport.Application.Abstractions;
using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;
using CustomerImport.Domain.Users;
using CustomerImport.Infrastructure.Importing;
using CustomerImport.Infrastructure.Persistence.Entities;
using CustomerImport.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CustomerImport.IntegrationTests.Importing;

[Collection("postgres")]
public sealed class ImportBatchWriterTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset _firstUpload = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _leaseDuration = TimeSpan.FromMinutes(2);

    private PostgresImportJobQueue _queue = null!;
    private PostgresImportBatchWriter _writer = null!;
    private Guid? _userId;
    private int _jobCount;

    public async Task InitializeAsync()
    {
        await fixture.ResetAsync();
        var options = Options.Create(new ImportOptions { LeaseDuration = _leaseDuration });
        _queue = new PostgresImportJobQueue(fixture.DataSource, options);
        _writer = new PostgresImportBatchWriter(fixture.DataSource, options, NullLogger<PostgresImportBatchWriter>.Instance);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Writes_valid_rows_errors_and_counters_in_one_commit()
    {
        var job = await SeedAndClaimJobAsync("worker-a");
        var batch = new ImportBatch(
            LastRowNumber: 6,
            Valid: [ValidRow(2, "C-1", SyntheticNationalId.From(1)), ValidRow(4, "C-2", SyntheticNationalId.From(2)), ValidRow(6, "C-3", SyntheticNationalId.From(3))],
            Rejected: [Rejected(3, RowErrorCodes.EMAIL_INVALID), Rejected(5, RowErrorCodes.PHONE_INVALID, RowErrorCodes.NAME_INVALID)]);

        var result = await _writer.WriteAsync(job, batch, CancellationToken.None);

        Assert.Equal(new BatchResult(Inserted: 3, Duplicates: 0, Failed: 2), result);
        Assert.Equal(3, await CountAsync("customers"));

        var errors = await ReadErrorsAsync(job.Id);
        Assert.Equal([3, 5], errors.Select(e => e.RowNumber));
        Assert.All(errors, e => Assert.Equal(RowErrorType.Validation, e.ErrorType));
        Assert.Equal([RowErrorCodes.PHONE_INVALID, RowErrorCodes.NAME_INVALID], errors[1].ErrorCodes);
        Assert.Equal("PHONE_INVALID mesajı | NAME_INVALID mesajı", errors[1].ErrorMessage);
        Assert.Equal("raw-5", errors[1].RawData);

        var row = await ReadJobAsync(job.Id);
        Assert.Equal((5, 3, 2, 0, 6), (row.ProcessedRows, row.SuccessRows, row.FailedRows, row.DuplicateRows, row.LastCommittedRow));
    }

    [Fact]
    public async Task Duplicate_inside_batch_keeps_lowest_row_number()
    {
        var job = await SeedAndClaimJobAsync("worker-a");
        var shared = SyntheticNationalId.From(1);

        // The higher row number comes first in the list, so only ORDER BY row_number can make row 2 win.
        var batch = new ImportBatch(5, [ValidRow(5, "C-5", shared), ValidRow(2, "C-2", shared)], []);

        var result = await _writer.WriteAsync(job, batch, CancellationToken.None);

        Assert.Equal(new BatchResult(Inserted: 1, Duplicates: 1, Failed: 0), result);

        await using var context = fixture.CreateDbContext();
        var customer = await context.Customers.AsNoTracking().SingleAsync();
        Assert.Equal(2, customer.SourceRowNumber);

        var error = Assert.Single(await ReadErrorsAsync(job.Id));
        Assert.Equal(5, error.RowNumber);
        Assert.Equal(RowErrorType.Duplicate, error.ErrorType);
        Assert.Equal([RowErrorCodes.DUPLICATE_NATIONAL_ID], error.ErrorCodes);
    }

    [Fact]
    public async Task Duplicate_against_existing_customer_reports_which_key_matched()
    {
        var job = await SeedAndClaimJobAsync("worker-a");
        await _writer.WriteAsync(
            job, new ImportBatch(3, [ValidRow(2, "C-1", SyntheticNationalId.From(1)), ValidRow(3, "C-2", SyntheticNationalId.From(2))], []), CancellationToken.None);

        var second = new ImportBatch(
            LastRowNumber: 6,
            Valid: [ValidRow(4, "C-1", SyntheticNationalId.From(9)), ValidRow(5, "C-9", SyntheticNationalId.From(1)), ValidRow(6, "C-2", SyntheticNationalId.From(2))],
            Rejected: []);
        var result = await _writer.WriteAsync(job, second, CancellationToken.None);

        Assert.Equal(new BatchResult(Inserted: 0, Duplicates: 3, Failed: 0), result);
        Assert.Equal(2, await CountAsync("customers"));

        var errors = await ReadErrorsAsync(job.Id);
        Assert.Equal([RowErrorCodes.DUPLICATE_CUSTOMER_ID], errors[0].ErrorCodes);
        Assert.Equal("Customer ID daha önce kaydedilmiş bir müşteriye ait.", errors[0].ErrorMessage);
        Assert.Equal([RowErrorCodes.DUPLICATE_NATIONAL_ID], errors[1].ErrorCodes);
        Assert.Equal("National ID daha önce kaydedilmiş bir müşteriye ait.", errors[1].ErrorMessage);
        Assert.Equal([RowErrorCodes.DUPLICATE_CUSTOMER_ID, RowErrorCodes.DUPLICATE_NATIONAL_ID], errors[2].ErrorCodes);
        Assert.Equal("Customer ID ve National ID daha önce kaydedilmiş bir müşteriye ait.", errors[2].ErrorMessage);
        Assert.Equal("raw-6", errors[2].RawData);

        var row = await ReadJobAsync(job.Id);
        Assert.Equal((5, 2, 0, 3, 6), (row.ProcessedRows, row.SuccessRows, row.FailedRows, row.DuplicateRows, row.LastCommittedRow));
    }

    [Fact]
    public async Task Stale_worker_write_is_rejected_and_leaves_no_rows()
    {
        var stale = await SeedAndClaimJobAsync("worker-a");
        await ExpireLeaseAsync(stale.Id);
        await ClaimAsync("worker-b");
        var batch = new ImportBatch(3, [ValidRow(2, "C-1", SyntheticNationalId.From(1))], [Rejected(3, RowErrorCodes.EMAIL_INVALID)]);

        var error = await Assert.ThrowsAsync<LeaseLostException>(
            () => _writer.WriteAsync(stale, batch, CancellationToken.None));

        Assert.Equal(stale.Id, error.JobId);
        Assert.Equal(0, await CountAsync("customers"));
        Assert.Equal(0, await CountAsync("import_row_errors"));
    }

    [Fact]
    public async Task Failure_mid_transaction_rolls_back_everything()
    {
        var job = await SeedAndClaimJobAsync("worker-a");

        // The same row number twice violates ux_import_row_errors_job_row in step 5, after steps 2-4 already wrote.
        var batch = new ImportBatch(
            LastRowNumber: 4,
            Valid: [ValidRow(2, "C-1", SyntheticNationalId.From(1)), ValidRow(3, "C-2", SyntheticNationalId.From(2))],
            Rejected: [Rejected(4, RowErrorCodes.EMAIL_INVALID), Rejected(4, RowErrorCodes.PHONE_INVALID)]);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => _writer.WriteAsync(job, batch, CancellationToken.None));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);
        Assert.Equal(0, await CountAsync("customers"));
        Assert.Equal(0, await CountAsync("import_row_errors"));

        var row = await ReadJobAsync(job.Id);
        Assert.Equal((0, 0, 0, 0, 1), (row.ProcessedRows, row.SuccessRows, row.FailedRows, row.DuplicateRows, row.LastCommittedRow));
    }

    [Fact]
    public async Task Two_jobs_writing_overlapping_customers_concurrently_never_duplicate()
    {
        // Five batches of 400: the middle batch of both jobs holds keys 801-1200, inserted in opposite order,
        // so the two transactions meet on the same keys and wait for each other (often a deadlock and a retry).
        const int customerCount = 2000;
        const int batchSize = 400;
        var keys = Enumerable.Range(1, customerCount)
            .Select(i => (CustomerNo: $"C-{i:D5}", NationalId: SyntheticNationalId.From(i)))
            .ToArray();
        var jobA = await SeedAndClaimJobAsync("worker-a");
        var jobB = await SeedAndClaimJobAsync("worker-b");
        var batchesA = ToBatches(keys, batchSize);
        var batchesB = ToBatches(keys.Reverse().ToArray(), batchSize);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writeA = Task.Run(() => WriteSequentiallyAsync(jobA, batchesA, gate.Task));
        var writeB = Task.Run(() => WriteSequentiallyAsync(jobB, batchesB, gate.Task));
        gate.SetResult();
        await Task.WhenAll(writeA, writeB);

        Assert.Equal(customerCount, await CountAsync("customers"));
        Assert.Equal(customerCount, await CountAsync("import_row_errors"));

        var rowA = await ReadJobAsync(jobA.Id);
        var rowB = await ReadJobAsync(jobB.Id);
        Assert.Equal(customerCount, rowA.SuccessRows + rowB.SuccessRows);
        Assert.Equal(customerCount, rowA.DuplicateRows + rowB.DuplicateRows);
        Assert.All([rowA, rowB], row =>
        {
            Assert.Equal(customerCount, row.ProcessedRows);
            Assert.Equal(row.ProcessedRows, row.SuccessRows + row.FailedRows + row.DuplicateRows);
            Assert.Equal(customerCount + 1, row.LastCommittedRow);
        });
    }

    [Fact]
    public async Task Write_extends_the_lease()
    {
        var job = await SeedAndClaimJobAsync("worker-a");
        await ExpireLeaseAsync(job.Id);

        await _writer.WriteAsync(job, new ImportBatch(2, [ValidRow(2, "C-1", SyntheticNationalId.From(1))], []), CancellationToken.None);

        // imported_at defaults to now(), the same transaction timestamp step 6 uses for the new lease.
        await using var context = fixture.CreateDbContext();
        var customer = await context.Customers.AsNoTracking().SingleAsync();
        var row = await ReadJobAsync(job.Id);
        Assert.Equal(customer.ImportedAt + _leaseDuration, row.LeaseExpiresAt);
        Assert.Null(await _queue.TryClaimAsync("worker-b", CancellationToken.None));
    }

    [Fact]
    public async Task Rejected_only_batch_writes_errors_and_counters()
    {
        var job = await SeedAndClaimJobAsync("worker-a");
        var batch = new ImportBatch(3, [], [Rejected(2, RowErrorCodes.EMAIL_INVALID), Rejected(3, RowErrorCodes.PHONE_INVALID)]);

        var result = await _writer.WriteAsync(job, batch, CancellationToken.None);

        Assert.Equal(new BatchResult(Inserted: 0, Duplicates: 0, Failed: 2), result);
        Assert.Equal(0, await CountAsync("customers"));
        Assert.Equal([2, 3], (await ReadErrorsAsync(job.Id)).Select(e => e.RowNumber));

        var row = await ReadJobAsync(job.Id);
        Assert.Equal((2, 0, 2, 0, 3), (row.ProcessedRows, row.SuccessRows, row.FailedRows, row.DuplicateRows, row.LastCommittedRow));
    }

    [Fact]
    public async Task Serialization_failure_is_retried_and_batch_is_written_once()
    {
        var job = await SeedAndClaimJobAsync("worker-a");
        var batch = new ImportBatch(
            LastRowNumber: 4,
            Valid: [ValidRow(2, "C-1", SyntheticNationalId.From(1)), ValidRow(3, "C-2", SyntheticNationalId.From(2))],
            Rejected: [Rejected(4, RowErrorCodes.EMAIL_INVALID)]);

        BatchResult result;
        long attempts;
        try
        {
            await InjectSerializationFailuresAsync(failures: 1, atCommit: false);
            result = await _writer.WriteAsync(job, batch, CancellationToken.None);
            attempts = await ReadInjectedCallCountAsync();
        }
        finally
        {
            await RemoveInjectedFailuresAsync();
        }

        Assert.Equal(2, attempts);
        Assert.Equal(new BatchResult(Inserted: 2, Duplicates: 0, Failed: 1), result);
        Assert.Equal(2, await CountAsync("customers"));
        Assert.Equal(1, await CountAsync("import_row_errors"));

        var row = await ReadJobAsync(job.Id);
        Assert.Equal((3, 2, 1, 0, 4), (row.ProcessedRows, row.SuccessRows, row.FailedRows, row.DuplicateRows, row.LastCommittedRow));
    }

    [Fact]
    public async Task Persistent_serialization_failure_gives_up_after_three_attempts()
    {
        var job = await SeedAndClaimJobAsync("worker-a");
        var batch = new ImportBatch(3, [ValidRow(2, "C-1", SyntheticNationalId.From(1))], [Rejected(3, RowErrorCodes.EMAIL_INVALID)]);

        PostgresException error;
        long attempts;
        try
        {
            await InjectSerializationFailuresAsync(failures: int.MaxValue, atCommit: false);
            error = await Assert.ThrowsAsync<PostgresException>(() => _writer.WriteAsync(job, batch, CancellationToken.None));
            attempts = await ReadInjectedCallCountAsync();
        }
        finally
        {
            await RemoveInjectedFailuresAsync();
        }

        Assert.Equal(PostgresErrorCodes.SerializationFailure, error.SqlState);
        Assert.Equal(3, attempts);
        Assert.Equal(0, await CountAsync("customers"));
        Assert.Equal(0, await CountAsync("import_row_errors"));

        var row = await ReadJobAsync(job.Id);
        Assert.Equal((0, 0, 0, 0, 1), (row.ProcessedRows, row.SuccessRows, row.FailedRows, row.DuplicateRows, row.LastCommittedRow));
    }

    [Fact]
    public async Task Failure_raised_by_commit_is_not_retried()
    {
        var job = await SeedAndClaimJobAsync("worker-a");
        var batch = new ImportBatch(2, [ValidRow(2, "C-1", SyntheticNationalId.From(1))], []);

        // The deferred trigger fails inside COMMIT, the one place where the client cannot know the outcome in general.
        PostgresException error;
        long attempts;
        try
        {
            await InjectSerializationFailuresAsync(failures: 1, atCommit: true);
            error = await Assert.ThrowsAsync<PostgresException>(() => _writer.WriteAsync(job, batch, CancellationToken.None));
            attempts = await ReadInjectedCallCountAsync();
        }
        finally
        {
            await RemoveInjectedFailuresAsync();
        }

        Assert.Equal(PostgresErrorCodes.SerializationFailure, error.SqlState);
        Assert.Equal(1, attempts);
        Assert.Equal(0, await CountAsync("customers"));
    }

    /// <summary>
    /// Test-only fault injection on customers: the trigger raises SQLSTATE 40001 while nextval stays at or below
    /// <paramref name="failures"/>. A sequence is not rolled back, so it also counts the writer's attempts.
    /// atCommit = true uses a deferred constraint trigger, which fires inside COMMIT.
    /// </summary>
    private async Task InjectSerializationFailuresAsync(int failures, bool atCommit)
    {
        var trigger = atCommit
            ? "CREATE CONSTRAINT TRIGGER test_inject_failure AFTER INSERT ON customers DEFERRABLE INITIALLY DEFERRED FOR EACH ROW"
            : "CREATE TRIGGER test_inject_failure BEFORE INSERT ON customers FOR EACH STATEMENT";

        await ExecuteSqlAsync($"""
            CREATE SEQUENCE test_inject_failure_seq;
            CREATE FUNCTION test_inject_failure() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF nextval('test_inject_failure_seq') <= {failures} THEN
                    RAISE EXCEPTION 'injected serialization failure' USING ERRCODE = 'serialization_failure';
                END IF;
                RETURN NULL;
            END $$;
            {trigger} EXECUTE FUNCTION test_inject_failure();
            """);
    }

    private async Task<long> ReadInjectedCallCountAsync()
    {
        await using var command = fixture.DataSource.CreateCommand("SELECT last_value FROM test_inject_failure_seq");
        return (long)(await command.ExecuteScalarAsync())!;
    }

    // The fixture's database is shared by every test, so the injected objects never outlive the test.
    private Task RemoveInjectedFailuresAsync() => ExecuteSqlAsync("""
        DROP TRIGGER IF EXISTS test_inject_failure ON customers;
        DROP FUNCTION IF EXISTS test_inject_failure();
        DROP SEQUENCE IF EXISTS test_inject_failure_seq;
        """);

    private async Task ExecuteSqlAsync(string sql)
    {
        await using var command = fixture.DataSource.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    private async Task WriteSequentiallyAsync(ClaimedJob job, IReadOnlyList<ImportBatch> batches, Task gate)
    {
        await gate;
        foreach (var batch in batches)
        {
            await _writer.WriteAsync(job, batch, CancellationToken.None);
        }
    }

    /// <summary>Lays the keys out as one file: data rows start at 2, each batch's checkpoint is its last row.</summary>
    private static List<ImportBatch> ToBatches((string CustomerNo, string NationalId)[] keys, int batchSize) =>
        keys.Select((key, index) => ValidRow(index + 2, key.CustomerNo, key.NationalId))
            .Chunk(batchSize)
            .Select(chunk => new ImportBatch(chunk[^1].RowNumber, chunk, []))
            .ToList();

    private static ValidCustomer ValidRow(int rowNumber, string customerNo, string nationalId) => new(
        rowNumber,
        customerNo,
        "Ayşe",
        "Yılmaz",
        nationalId,
        $"{customerNo.ToLowerInvariant()}@example.com",
        "+905551112233",
        new DateOnly(1990, 1, 15),
        new DateTimeOffset(2024, 5, 1, 13, 30, 0, TimeSpan.FromHours(3)),
        $"raw-{rowNumber}");

    private static RejectedRow Rejected(int rowNumber, params string[] codes) => new(
        rowNumber,
        RowErrorType.Validation,
        codes.Select(code => new FieldError(code, "field", $"{code} mesajı")).ToList(),
        $"raw-{rowNumber}");

    private async Task<ClaimedJob> SeedAndClaimJobAsync(string workerId)
    {
        _userId ??= await fixture.SeedUserAsync(Roles.Operator);
        _jobCount++;

        var job = ImportJob.Create(
            Guid.CreateVersion7(),
            $"IMP-20261130-{_jobCount:D6}",
            "customers.csv",
            $"{Guid.NewGuid():N}.csv",
            fileSizeBytes: 10,
            contentSha256: new string('a', 64),
            _userId.Value,
            _firstUpload.AddSeconds(_jobCount));

        await using (var context = fixture.CreateDbContext())
        {
            context.ImportJobs.Add(job);
            await context.SaveChangesAsync();
        }

        var claimed = await ClaimAsync(workerId);
        Assert.Equal(job.Id, claimed.Id);
        return claimed;
    }

    private async Task<ClaimedJob> ClaimAsync(string workerId)
    {
        var claimed = await _queue.TryClaimAsync(workerId, CancellationToken.None);
        Assert.NotNull(claimed);
        return claimed;
    }

    private async Task<ImportJob> ReadJobAsync(Guid id)
    {
        await using var context = fixture.CreateDbContext();
        return await context.ImportJobs.AsNoTracking().SingleAsync(j => j.Id == id);
    }

    private async Task<List<ImportRowError>> ReadErrorsAsync(Guid jobId)
    {
        await using var context = fixture.CreateDbContext();
        return await context.ImportRowErrors.AsNoTracking()
            .Where(e => e.JobId == jobId)
            .OrderBy(e => e.RowNumber)
            .ToListAsync();
    }

    private async Task<long> CountAsync(string table)
    {
        await using var command = fixture.DataSource.CreateCommand($"SELECT count(*) FROM {table}");
        return (long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Simulates an expired lease without waiting for it.</summary>
    private async Task ExpireLeaseAsync(Guid id)
    {
        await using var command = fixture.DataSource.CreateCommand(
            "UPDATE import_jobs SET lease_expires_at = now() - interval '1 second' WHERE id = $1");
        command.Parameters.AddWithValue(id);
        await command.ExecuteNonQueryAsync();
    }
}
