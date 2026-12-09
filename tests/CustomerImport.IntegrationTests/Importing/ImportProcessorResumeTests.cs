using System.Globalization;
using System.Text;
using CustomerImport.Application;
using CustomerImport.Application.Abstractions;
using CustomerImport.Application.Imports;
using CustomerImport.Application.Validation;
using CustomerImport.Domain.Imports;
using CustomerImport.Domain.Users;
using CustomerImport.Infrastructure.Importing;
using CustomerImport.Infrastructure.Storage;
using CustomerImport.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CustomerImport.IntegrationTests.Importing;

[Collection("postgres")]
public sealed class ImportProcessorResumeTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string Header = "Customer ID,First Name,Last Name,National ID,Email,Phone,Birth Date,Created Date";
    private const int RecordCount = 1000;
    private const int BatchSize = 100;

    private readonly string _storageDirectory = Path.Combine(Path.GetTempPath(), $"resume-tests-{Guid.NewGuid():N}");
    private IOptions<ImportOptions> _options = null!;
    private PostgresImportJobQueue _queue = null!;
    private PostgresImportBatchWriter _writer = null!;
    private LocalFileStorage _storage = null!;
    private ServiceProvider _application = null!;

    public async Task InitializeAsync()
    {
        await fixture.ResetAsync();
        _options = Options.Create(new ImportOptions
        {
            BatchSize = BatchSize,
            StoragePath = _storageDirectory,
            LeaseDuration = TimeSpan.FromMinutes(2),
        });
        _queue = new PostgresImportJobQueue(fixture.DataSource, _options);
        _writer = new PostgresImportBatchWriter(fixture.DataSource, _options, NullLogger<PostgresImportBatchWriter>.Instance);
        _storage = new LocalFileStorage(_options);
        _application = new ServiceCollection().AddApplication().BuildServiceProvider();
    }

    public async Task DisposeAsync()
    {
        await _application.DisposeAsync();
        Directory.Delete(_storageDirectory, recursive: true);
    }

    [Fact]
    public async Task Crash_after_some_batches_then_resume_imports_each_row_exactly_once()
    {
        var jobId = await SeedJobAsync(CsvFile());

        // Run 1: batches 1-3 (rows 2-301) commit, then the worker "crashes" on batch 4.
        var first = await ClaimAsync("worker-a");
        await CreateProcessor(new CrashingBatchWriter(_writer, crashOnWrite: 4)).ProcessAsync(first, CancellationToken.None);

        var afterCrash = await ReadJobAsync(jobId);
        Assert.Equal(ImportStatus.Processing, afterCrash.Status);
        Assert.Equal((RecordCount, 300, 301), (afterCrash.TotalRows, afterCrash.ProcessedRows, afterCrash.LastCommittedRow));

        // Run 2: another worker takes over after the lease expires and continues after the checkpoint.
        await ExpireLeaseAsync(jobId);
        var second = await ClaimAsync("worker-b");
        Assert.Equal((2, 301, RecordCount), (second.Attempt, second.LastCommittedRow, second.TotalRows));
        await CreateProcessor(_writer).ProcessAsync(second, CancellationToken.None);

        Assert.Equal(950, await CountAsync("SELECT count(*) FROM customers"));
        Assert.Equal(950, await CountAsync("SELECT count(DISTINCT source_row_number) FROM customers"));
        Assert.Equal(50, await CountAsync("SELECT count(*) FROM import_row_errors"));

        var job = await ReadJobAsync(jobId);
        Assert.Equal(ImportStatus.PartiallyCompleted, job.Status);
        Assert.Equal(
            (RecordCount, RecordCount, 950, 30, 20),
            (job.TotalRows, job.ProcessedRows, job.SuccessRows, job.FailedRows, job.DuplicateRows));
    }

    [Fact]
    public async Task Crash_right_after_a_commit_then_resume_imports_each_row_exactly_once()
    {
        var jobId = await SeedJobAsync(CsvFile());

        // Run 1: batch 4 commits (rows 2-401), then the worker "crashes" before it does anything else.
        var first = await ClaimAsync("worker-a");
        await CreateProcessor(new CrashAfterCommitBatchWriter(_writer, crashAfterWrite: 4)).ProcessAsync(first, CancellationToken.None);

        var afterCrash = await ReadJobAsync(jobId);
        Assert.Equal(ImportStatus.Processing, afterCrash.Status);
        Assert.Equal((RecordCount, 400, 401), (afterCrash.TotalRows, afterCrash.ProcessedRows, afterCrash.LastCommittedRow));

        // Run 2: the checkpoint already includes the batch that "crashed", so it is not written a second time.
        await ExpireLeaseAsync(jobId);
        var second = await ClaimAsync("worker-b");
        Assert.Equal((2, 401), (second.Attempt, second.LastCommittedRow));
        await CreateProcessor(_writer).ProcessAsync(second, CancellationToken.None);

        Assert.Equal(950, await CountAsync("SELECT count(*) FROM customers"));
        Assert.Equal(950, await CountAsync("SELECT count(DISTINCT source_row_number) FROM customers"));
        Assert.Equal(50, await CountAsync("SELECT count(*) FROM import_row_errors"));
        Assert.Equal(50, await CountAsync("SELECT count(DISTINCT row_number) FROM import_row_errors"));

        var job = await ReadJobAsync(jobId);
        Assert.Equal(ImportStatus.PartiallyCompleted, job.Status);
        Assert.Equal(
            (RecordCount, RecordCount, 950, 30, 20),
            (job.TotalRows, job.ProcessedRows, job.SuccessRows, job.FailedRows, job.DuplicateRows));
    }

    // PostgreSQL text cannot hold U+0000; before the reader cleaned the raw line, COPY failed with 22021 on every attempt.
    [Fact]
    public async Task Row_with_nul_character_is_rejected_and_the_rest_of_the_file_is_imported()
    {
        var text = new StringBuilder(Header).Append('\n');
        for (var i = 0; i < 5; i++)
        {
            var firstName = i == 2 ? "Ay\0şe" : "Ayşe";
            text.Append(CultureInfo.InvariantCulture, $"C-{i:D5},{firstName},Yılmaz,{SyntheticNationalId.From(i + 1)},user{i}@example.com,05321234567,1990-04-15,2024-01-05\n");
        }

        var jobId = await SeedJobAsync(Encoding.UTF8.GetBytes(text.ToString()));

        await CreateProcessor(_writer).ProcessAsync(await ClaimAsync("worker-a"), CancellationToken.None);

        var job = await ReadJobAsync(jobId);
        Assert.Equal(ImportStatus.PartiallyCompleted, job.Status);
        Assert.Equal((5, 5, 4, 1, 0), (job.TotalRows, job.ProcessedRows, job.SuccessRows, job.FailedRows, job.DuplicateRows));
        Assert.Equal(4, await CountAsync("SELECT count(*) FROM customers"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM import_row_errors WHERE row_number = 4 AND 'NAME_INVALID' = ANY(error_codes)"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM import_row_errors WHERE row_number = 4 AND raw_data LIKE 'C-00002,Ay' || chr(65533) || 'şe,%'"));
    }

    // Extra columns are allowed and not validated, so a NUL there reaches the staging COPY (raw_line) on a valid row.
    [Fact]
    public async Task Valid_row_with_nul_in_an_extra_column_is_imported()
    {
        var text = new StringBuilder(Header).Append(",Note\n");
        for (var i = 0; i < 3; i++)
        {
            var note = i == 1 ? "a\0b" : "ok";
            text.Append(CultureInfo.InvariantCulture, $"C-{i:D5},Ayşe,Yılmaz,{SyntheticNationalId.From(i + 1)},user{i}@example.com,05321234567,1990-04-15,2024-01-05,{note}\n");
        }

        var jobId = await SeedJobAsync(Encoding.UTF8.GetBytes(text.ToString()));

        await CreateProcessor(_writer).ProcessAsync(await ClaimAsync("worker-a"), CancellationToken.None);

        var job = await ReadJobAsync(jobId);
        Assert.Equal(ImportStatus.Completed, job.Status);
        Assert.Equal((3, 3, 3), (job.TotalRows, job.ProcessedRows, job.SuccessRows));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM customers WHERE source_row_number = 3"));
    }

    // The validator comes from AddApplication, so the rules run in their production order.
    private ImportProcessor CreateProcessor(IImportBatchWriter writer) => new(
        new CsvHelperCustomerReader(),
        _application.GetRequiredService<CustomerRowValidator>(),
        writer,
        _queue,
        _storage,
        _options,
        TimeProvider.System,
        NullLogger<ImportProcessor>.Instance);

    /// <summary>
    /// 1,000 records (rows 2-1001): every 33rd has an invalid e-mail (30 rows), every 50th repeats the keys of one of
    /// the first 20 records (20 rows), the other 950 are valid and unique. The three groups do not overlap, and the
    /// duplicates fall on both sides of the crash, so run 2 meets customers that run 1 committed.
    /// </summary>
    private static byte[] CsvFile()
    {
        var text = new StringBuilder(Header).Append('\n');
        for (var i = 0; i < RecordCount; i++)
        {
            var key = i % 50 == 49 ? i / 50 : i;
            var email = i % 33 == 32 ? "not-an-email" : $"user{i}@example.com";
            text.Append(CultureInfo.InvariantCulture, $"C-{key:D5},Ayşe,Yılmaz,{SyntheticNationalId.From(key + 1)},{email},05321234567,1990-04-15,2024-01-05\n");
        }

        return Encoding.UTF8.GetBytes(text.ToString());
    }

    private async Task<Guid> SeedJobAsync(byte[] content)
    {
        var stored = await _storage.SaveAsync(new MemoryStream(content), long.MaxValue, CancellationToken.None);
        var userId = await fixture.SeedUserAsync(Roles.Operator);
        var job = ImportJob.Create(
            Guid.CreateVersion7(),
            "IMP-20261130-000001",
            "customers.csv",
            stored.StoredFileName,
            stored.SizeBytes,
            stored.Sha256,
            userId,
            DateTimeOffset.UtcNow);

        await using var context = fixture.CreateDbContext();
        context.ImportJobs.Add(job);
        await context.SaveChangesAsync();
        return job.Id;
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

    private async Task<long> CountAsync(string sql)
    {
        await using var command = fixture.DataSource.CreateCommand(sql);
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

    /// <summary>Passes writes through to the real writer until the given one, which fails before reaching the database.</summary>
    private sealed class CrashingBatchWriter(IImportBatchWriter inner, int crashOnWrite) : IImportBatchWriter
    {
        private int _writes;

        public Task<BatchResult> WriteAsync(ClaimedJob job, ImportBatch batch, CancellationToken ct)
        {
            _writes++;
            return _writes == crashOnWrite
                ? throw new InvalidOperationException("Simulated worker crash.")
                : inner.WriteAsync(job, batch, ct);
        }
    }

    /// <summary>Lets the real writer commit the given write, then fails as if the process died right after the commit.</summary>
    private sealed class CrashAfterCommitBatchWriter(IImportBatchWriter inner, int crashAfterWrite) : IImportBatchWriter
    {
        private int _writes;

        public async Task<BatchResult> WriteAsync(ClaimedJob job, ImportBatch batch, CancellationToken ct)
        {
            var result = await inner.WriteAsync(job, batch, ct);
            return ++_writes == crashAfterWrite
                ? throw new InvalidOperationException("Simulated worker crash after commit.")
                : result;
        }
    }
}
