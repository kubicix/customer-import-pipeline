using CustomerImport.Application.Imports;

namespace CustomerImport.Application.Abstractions;

/// <summary>
/// The import_jobs table used as a work queue. Every method except <see cref="TryClaimAsync"/> is fenced on the
/// claim (worker id + attempt) and throws <see cref="LeaseLostException"/> when the job is no longer owned.
/// </summary>
public interface IImportJobQueue
{
    /// <summary>Claims the oldest pending job (or one whose lease expired); null when there is nothing to do.</summary>
    Task<ClaimedJob?> TryClaimAsync(string workerId, CancellationToken ct);

    Task SetTotalRowsAsync(ClaimedJob job, int totalRows, CancellationToken ct);

    /// <summary>Finishes the job; the final status is resolved from its counters by ImportStatusPolicy.</summary>
    Task CompleteAsync(ClaimedJob job, CancellationToken ct);

    Task FailAsync(ClaimedJob job, string failureCode, string reason, CancellationToken ct);

    /// <summary>Graceful shutdown: the job goes back to Pending, keeps its checkpoint and does not use up an attempt.</summary>
    Task ReleaseAsync(ClaimedJob job, CancellationToken ct);
}
