using System.Globalization;
using System.Text;
using CustomerImport.Application.Abstractions;
using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;
using CustomerImport.Infrastructure.Importing;
using CustomerImport.UnitTests.Validation;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace CustomerImport.UnitTests.Imports;

/// <summary>
/// The real CSV reader and validator with hand-written fakes for the queue, the writer and the storage.
/// Queue and writer append to one shared call list, so a test can assert the order of everything that happened.
/// </summary>
public class ImportProcessorTests
{
    private const string Header = "Customer ID,First Name,Last Name,National ID,Email,Phone,Birth Date,Created Date";
    private const string StoredFileName = "0123456789abcdef0123456789abcdef.csv";

    // The database default for a new job: the header (row 1) counts as already handled.
    private const int NewJobCheckpoint = 1;

    private readonly List<string> _calls = [];
    private readonly RecordingQueue _queue;
    private readonly RecordingWriter _writer;
    private readonly InMemoryFileStorage _storage = new();

    public ImportProcessorTests()
    {
        _queue = new RecordingQueue(_calls);
        _writer = new RecordingWriter(_calls);
    }

    [Fact]
    public async Task Splits_rows_into_batches_and_completes()
    {
        _storage.Add(StoredFileName, CsvFile(records: 7, invalidRowNumbers: 3));

        await CreateProcessor().ProcessAsync(NewJob(), CancellationToken.None);

        Assert.Equal([4, 7, 8], _writer.Batches.Select(b => b.LastRowNumber));
        Assert.Equal([3, 3, 1], _writer.Batches.Select(b => b.Valid.Count + b.Rejected.Count));

        var first = _writer.Batches[0];
        Assert.Equal([2, 4], first.Valid.Select(c => c.RowNumber));
        var rejected = Assert.Single(first.Rejected);
        Assert.Equal(3, rejected.RowNumber);
        Assert.Equal(RowErrorType.Validation, rejected.Type);
        Assert.Equal(RowErrorCodes.EMAIL_INVALID, Assert.Single(rejected.Errors).Code);
        Assert.StartsWith("C-3,", rejected.RawLine, StringComparison.Ordinal);

        Assert.Single(_calls, call => call == "Complete");
        Assert.Equal("Complete", _calls[^1]);
    }

    [Fact]
    public async Task Sets_total_rows_before_first_batch()
    {
        _storage.Add(StoredFileName, CsvFile(records: 7));

        await CreateProcessor().ProcessAsync(NewJob(), CancellationToken.None);

        Assert.Equal(["SetTotalRows:7", "Write:4", "Write:7", "Write:8", "Complete"], _calls);
    }

    [Fact]
    public async Task Resumed_job_skips_rows_up_to_checkpoint_and_does_not_recount()
    {
        _storage.Add(StoredFileName, CsvFile(records: 7));

        await CreateProcessor().ProcessAsync(NewJob(lastCommittedRow: 4, totalRows: 7), CancellationToken.None);

        Assert.Equal(["Write:7", "Write:8", "Complete"], _calls);
        Assert.Equal([5, 6, 7], _writer.Batches[0].Valid.Select(c => c.RowNumber));
        Assert.Equal(1, _storage.OpenCount);
    }

    [Fact]
    public async Task Resumed_job_whose_checkpoint_is_the_last_row_completes_without_writing()
    {
        // The worker died after the last batch committed but before CompleteAsync.
        _storage.Add(StoredFileName, CsvFile(records: 7));

        await CreateProcessor().ProcessAsync(NewJob(lastCommittedRow: 8, totalRows: 7), CancellationToken.None);

        Assert.Equal(["Complete"], _calls);
    }

    [Fact]
    public async Task Header_only_file_fails_with_EMPTY_FILE()
    {
        _storage.Add(StoredFileName, Encoding.UTF8.GetBytes($"{Header}\n"));

        await CreateProcessor().ProcessAsync(NewJob(), CancellationToken.None);

        Assert.Equal([$"Fail:{ImportFailureCodes.EMPTY_FILE}"], _calls);
    }

    [Fact]
    public async Task Zero_byte_file_fails_with_EMPTY_FILE()
    {
        // Unlike a header-only file this never reaches the count: the reader finds no header and throws.
        _storage.Add(StoredFileName, []);

        await CreateProcessor().ProcessAsync(NewJob(), CancellationToken.None);

        Assert.Equal([$"Fail:{ImportFailureCodes.EMPTY_FILE}"], _calls);
    }

    [Fact]
    public async Task Invalid_header_fails_job_without_retry()
    {
        _storage.Add(StoredFileName, Encoding.UTF8.GetBytes("Customer ID,Name\nC-1,Ayşe\n"));

        var error = await Record.ExceptionAsync(() => CreateProcessor().ProcessAsync(NewJob(), CancellationToken.None));

        Assert.Null(error);
        Assert.Equal([$"Fail:{ImportFailureCodes.INVALID_HEADER}"], _calls);
    }

    [Fact]
    public async Task Missing_file_fails_with_FILE_MISSING()
    {
        await CreateProcessor().ProcessAsync(NewJob(), CancellationToken.None);

        Assert.Equal([$"Fail:{ImportFailureCodes.FILE_MISSING}"], _calls);
        Assert.DoesNotContain(StoredFileName, _queue.FailReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lease_lost_stops_processing_without_fail_or_complete()
    {
        _storage.Add(StoredFileName, CsvFile(records: 7));
        var job = NewJob();
        _writer.BeforeWrite = writeNumber =>
        {
            if (writeNumber == 2)
            {
                throw new LeaseLostException(job.Id);
            }
        };

        await CreateProcessor().ProcessAsync(job, CancellationToken.None);

        Assert.Equal(["SetTotalRows:7", "Write:4"], _calls);
    }

    [Fact]
    public async Task Lease_lost_while_failing_the_job_does_not_escape()
    {
        _storage.Add(StoredFileName, Encoding.UTF8.GetBytes($"{Header}\n"));
        var job = NewJob();
        _queue.FailError = new LeaseLostException(job.Id);

        var error = await Record.ExceptionAsync(() => CreateProcessor().ProcessAsync(job, CancellationToken.None));

        Assert.Null(error);
        Assert.Equal([$"Fail:{ImportFailureCodes.EMPTY_FILE}"], _calls);
    }

    [Fact]
    public async Task Cancellation_releases_the_job()
    {
        _storage.Add(StoredFileName, CsvFile(records: 7));
        using var shutdown = new CancellationTokenSource();
        _writer.BeforeWrite = writeNumber =>
        {
            if (writeNumber == 2)
            {
                shutdown.Cancel();
            }
        };

        await CreateProcessor().ProcessAsync(NewJob(), shutdown.Token);

        Assert.Equal(["SetTotalRows:7", "Write:4", "Release"], _calls);
        Assert.False(_queue.ReleaseToken.IsCancellationRequested);
    }

    [Fact]
    public async Task Unexpected_writer_error_leaves_job_processing()
    {
        _storage.Add(StoredFileName, CsvFile(records: 7));
        _writer.BeforeWrite = _ => throw new InvalidOperationException("Simulated database outage.");

        var error = await Record.ExceptionAsync(() => CreateProcessor().ProcessAsync(NewJob(), CancellationToken.None));

        Assert.Null(error);
        Assert.Equal(["SetTotalRows:7"], _calls);
    }

    private ImportProcessor CreateProcessor() => new(
        new CsvHelperCustomerReader(),
        ValidationTestSupport.CreateValidator(),
        _writer,
        _queue,
        _storage,
        Options.Create(new ImportOptions { BatchSize = 3 }),
        new FakeTimeProvider(),
        NullLogger<ImportProcessor>.Instance);

    private static ClaimedJob NewJob(int lastCommittedRow = NewJobCheckpoint, int? totalRows = null) => new(
        Guid.CreateVersion7(),
        "IMP-20261130-000001",
        StoredFileName,
        "worker-a",
        Attempt: 1,
        lastCommittedRow,
        totalRows);

    /// <summary>Data records start at row 2; the listed row numbers get an invalid e-mail address.</summary>
    private static byte[] CsvFile(int records, params int[] invalidRowNumbers)
    {
        var text = new StringBuilder(Header).Append('\n');
        for (var rowNumber = 2; rowNumber < records + 2; rowNumber++)
        {
            var email = invalidRowNumbers.Contains(rowNumber) ? "not-an-email" : $"user{rowNumber}@example.com";
            text.Append(CultureInfo.InvariantCulture, $"C-{rowNumber},Ayşe,Yılmaz,10000000146,{email},05321234567,1990-04-15,2024-01-05\n");
        }

        return Encoding.UTF8.GetBytes(text.ToString());
    }

    private sealed class RecordingQueue(List<string> calls) : IImportJobQueue
    {
        public Exception? FailError { get; set; }

        public string? FailReason { get; private set; }

        public CancellationToken ReleaseToken { get; private set; }

        public Task<ClaimedJob?> TryClaimAsync(string workerId, CancellationToken ct) => throw new NotSupportedException();

        public Task SetTotalRowsAsync(ClaimedJob job, int totalRows, CancellationToken ct)
        {
            calls.Add($"SetTotalRows:{totalRows}");
            return Task.CompletedTask;
        }

        public Task CompleteAsync(ClaimedJob job, CancellationToken ct)
        {
            calls.Add("Complete");
            return Task.CompletedTask;
        }

        public Task FailAsync(ClaimedJob job, string failureCode, string reason, CancellationToken ct)
        {
            calls.Add($"Fail:{failureCode}");
            FailReason = reason;
            return FailError is null ? Task.CompletedTask : Task.FromException(FailError);
        }

        public Task ReleaseAsync(ClaimedJob job, CancellationToken ct)
        {
            calls.Add("Release");
            ReleaseToken = ct;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingWriter(List<string> calls) : IImportBatchWriter
    {
        /// <summary>Runs before each write with its 1-based number; may throw or cancel to simulate a failure.</summary>
        public Action<int>? BeforeWrite { get; set; }

        /// <summary>Copies of the batches: the processor clears and reuses its lists after every write.</summary>
        public List<ImportBatch> Batches { get; } = [];

        public Task<BatchResult> WriteAsync(ClaimedJob job, ImportBatch batch, CancellationToken ct)
        {
            BeforeWrite?.Invoke(Batches.Count + 1);
            ct.ThrowIfCancellationRequested();

            Batches.Add(new ImportBatch(batch.LastRowNumber, batch.Valid.ToList(), batch.Rejected.ToList()));
            calls.Add($"Write:{batch.LastRowNumber}");
            return Task.FromResult(new BatchResult(batch.Valid.Count, 0, batch.Rejected.Count));
        }
    }

    private sealed class InMemoryFileStorage : IFileStorage
    {
        private readonly Dictionary<string, byte[]> _files = [];

        public int OpenCount { get; private set; }

        public void Add(string storedFileName, byte[] content) => _files[storedFileName] = content;

        // A fresh stream per call, like a real file: the reader reads each stream from the start.
        public Stream OpenRead(string storedFileName)
        {
            OpenCount++;
            return _files.TryGetValue(storedFileName, out var content)
                ? new MemoryStream(content, writable: false)
                : throw new FileNotFoundException("Stored file not found.");
        }

        public Task<StoredFile> SaveAsync(Stream content, long maxBytes, CancellationToken ct) => throw new NotSupportedException();

        public Task DeleteAsync(string storedFileName, CancellationToken ct) => throw new NotSupportedException();
    }
}
