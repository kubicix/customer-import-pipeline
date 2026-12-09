using CustomerImport.Application.Abstractions;
using CustomerImport.Application.Validation;
using CustomerImport.Domain.Imports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CustomerImport.Application.Imports;

/// <summary>
/// Runs one claimed job: count the records once, then read, validate and write the file batch by batch from the
/// job's checkpoint, then complete. Each batch commits its rows together with the new checkpoint, so a job that
/// is resumed after a crash skips exactly the rows that are already committed. ProcessAsync never throws: every
/// outcome is either recorded on the job or, for unexpected errors, left to the lease expiry and the next attempt.
/// </summary>
public sealed partial class ImportProcessor(
    ICsvCustomerReader reader,
    CustomerRowValidator validator,
    IImportBatchWriter writer,
    IImportJobQueue queue,
    IFileStorage storage,
    IOptions<ImportOptions> options,
    TimeProvider timeProvider,
    ILogger<ImportProcessor> logger)
{
    private const int ProgressLogInterval = 50;

    private readonly int _batchSize = options.Value.BatchSize;

    public async Task ProcessAsync(ClaimedJob job, CancellationToken ct)
    {
        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["JobId"] = job.Id,
            ["JobNumber"] = job.JobNumber,
            ["Attempt"] = job.Attempt,
        });

        // Outer layer: also catches what FailAsync, ReleaseAsync and CompleteAsync throw.
        try
        {
            await ImportOrRecordFailureAsync(job, ct);
        }
        catch (LeaseLostException)
        {
            // Another worker owns the job now and continues from the last checkpoint.
            LogLeaseLost(logger);
        }
        catch (Exception ex)
        {
            // The job stays Processing; after the lease expires it is claimed again, until MaxAttempts fails it.
            // Npgsql leaves the error detail (which can hold key values) out of its messages unless told otherwise.
            LogUnexpectedError(logger, ex);
        }
    }

    // Inner layer: the outcomes that are decided here and recorded on the job.
    private async Task ImportOrRecordFailureAsync(ClaimedJob job, CancellationToken ct)
    {
        try
        {
            await ImportAsync(job, ct);
        }
        catch (CsvFormatException ex)
        {
            // The file itself is broken, so another attempt would fail the same way. Our messages hold no row data.
            LogFileRejected(logger, ex.Code);
            await queue.FailAsync(job, ex.Code, ex.Message, CancellationToken.None);
        }
        catch (FileNotFoundException)
        {
            LogFileRejected(logger, ImportFailureCodes.FILE_MISSING);
            await queue.FailAsync(job, ImportFailureCodes.FILE_MISSING, "Yüklenen dosya depoda bulunamadı.", CancellationToken.None);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown: hand the job back right away. The shutdown token is already cancelled, so it is not passed on.
            await queue.ReleaseAsync(job, CancellationToken.None);
            LogReleased(logger);
        }
    }

    private async Task ImportAsync(ClaimedJob job, CancellationToken ct)
    {
        var startedAt = timeProvider.GetTimestamp();
        LogStarted(logger, job.LastCommittedRow);

        // A resumed job already knows its total; the file does not change, so it is counted only once.
        if (job.TotalRows is null)
        {
            var totalRows = await CountRecordsAsync(job, ct);
            if (totalRows == 0)
            {
                LogFileRejected(logger, ImportFailureCodes.EMPTY_FILE);
                await queue.FailAsync(job, ImportFailureCodes.EMPTY_FILE, "Dosyada başlık satırından sonra kayıt yok.", CancellationToken.None);
                return;
            }

            await queue.SetTotalRowsAsync(job, totalRows, ct);
        }

        var rowCount = await ImportRowsAsync(job, ct);
        await queue.CompleteAsync(job, ct);

        // The 1 ms floor keeps a tiny file (or a fake clock in tests) from reporting an infinite rate.
        var elapsed = timeProvider.GetElapsedTime(startedAt);
        var rowsPerSecond = rowCount / Math.Max(elapsed.TotalSeconds, 0.001);
        LogFinished(logger, rowCount, elapsed, rowsPerSecond);
    }

    private async Task<int> CountRecordsAsync(ClaimedJob job, CancellationToken ct)
    {
        using var stream = storage.OpenRead(job.StoredFileName);
        return await reader.CountRecordsAsync(stream, ct);
    }

    // Returns the number of rows read in this run (rows before the checkpoint are skipped by the reader).
    private async Task<int> ImportRowsAsync(ClaimedJob job, CancellationToken ct)
    {
        using var stream = storage.OpenRead(job.StoredFileName);

        // Created once and cleared after every write, so memory holds at most one batch however large the file is.
        var valid = new List<ValidCustomer>(_batchSize);
        var rejected = new List<RejectedRow>(_batchSize);
        var lastRowNumber = job.LastCommittedRow;
        var rowCount = 0;
        var batchCount = 0;

        await foreach (var row in reader.ReadAsync(stream, job.LastCommittedRow, ct))
        {
            AddToBatch(row, valid, rejected);
            lastRowNumber = row.RowNumber;
            rowCount++;

            if (valid.Count + rejected.Count == _batchSize)
            {
                await FlushAsync(job, lastRowNumber, valid, rejected, ct);
                batchCount++;
                if (batchCount % ProgressLogInterval == 0)
                {
                    LogProgress(logger, batchCount, rowCount);
                }
            }
        }

        // The last, partial batch. Nothing is left when the file ended on a batch boundary or was already done.
        if (valid.Count + rejected.Count > 0)
        {
            await FlushAsync(job, lastRowNumber, valid, rejected, ct);
        }

        return rowCount;
    }

    private void AddToBatch(RawCustomerRow row, List<ValidCustomer> valid, List<RejectedRow> rejected)
    {
        var result = validator.Validate(row);
        if (result.Customer is not null)
        {
            valid.Add(result.Customer);
        }
        else
        {
            rejected.Add(new RejectedRow(row.RowNumber, RowErrorType.Validation, result.Errors, row.RawLine));
        }
    }

    // The writer is done with the lists once WriteAsync returns, so they can be cleared and refilled.
    private async Task FlushAsync(
        ClaimedJob job, int lastRowNumber, List<ValidCustomer> valid, List<RejectedRow> rejected, CancellationToken ct)
    {
        await writer.WriteAsync(job, new ImportBatch(lastRowNumber, valid, rejected), ct);
        valid.Clear();
        rejected.Clear();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Import started after checkpoint row {LastCommittedRow}")]
    private static partial void LogStarted(ILogger logger, int lastCommittedRow);

    [LoggerMessage(Level = LogLevel.Information, Message = "Import progress: {BatchCount} batches, {RowCount} rows in this run")]
    private static partial void LogProgress(ILogger logger, int batchCount, int rowCount);

    [LoggerMessage(Level = LogLevel.Information, Message = "Import finished: {RowCount} rows in {Elapsed} ({RowsPerSecond:F0} rows/s)")]
    private static partial void LogFinished(ILogger logger, int rowCount, TimeSpan elapsed, double rowsPerSecond);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Import failed: file rejected with {FailureCode}")]
    private static partial void LogFileRejected(ILogger logger, string failureCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Import stopped: the lease was lost to another worker")]
    private static partial void LogLeaseLost(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Import released on shutdown; it resumes from its last committed checkpoint")]
    private static partial void LogReleased(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Import interrupted by an unexpected error; the job is retried after its lease expires")]
    private static partial void LogUnexpectedError(ILogger logger, Exception exception);
}
