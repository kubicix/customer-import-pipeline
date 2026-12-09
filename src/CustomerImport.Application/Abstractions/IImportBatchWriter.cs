using CustomerImport.Application.Imports;

namespace CustomerImport.Application.Abstractions;

/// <summary>
/// Writes one batch atomically: new customers, rejected rows, counters and checkpoint commit together or not at all.
/// The database unique indexes decide which rows are duplicates. Throws <see cref="LeaseLostException"/> when the
/// job is no longer owned by the caller's claim. If the commit itself fails, the exception propagates and the
/// outcome is unknown; the job resumes from its committed checkpoint after the lease expires.
/// </summary>
public interface IImportBatchWriter
{
    Task<BatchResult> WriteAsync(ClaimedJob job, ImportBatch batch, CancellationToken ct);
}

/// <summary>
/// What one batch did; returned only after its commit succeeded. Inserted + Duplicates always equals the batch's
/// valid row count, because a batch is applied exactly once (a failed commit is never retried).
/// </summary>
public readonly record struct BatchResult(int Inserted, int Duplicates, int Failed);
