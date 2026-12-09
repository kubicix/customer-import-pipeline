using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Abstractions;

/// <summary>Creates and reads import jobs. Status changes are not here: the queue and the batch writer own them.</summary>
public interface IImportJobRepository
{
    /// <summary>Takes the next number from the database sequence: "IMP-yyyyMMdd-000001" (UTC date).</summary>
    Task<string> NextJobNumberAsync(DateTimeOffset now, CancellationToken ct);

    Task AddAsync(ImportJob job, CancellationToken ct);

    /// <summary>The job, or null when no job has this id. Read-only (not tracked).</summary>
    Task<ImportJob?> FindAsync(Guid id, CancellationToken ct);

    /// <summary>Newest first. Read-only (not tracked).</summary>
    Task<PagedResult<ImportJob>> ListAsync(ImportListFilter filter, CancellationToken ct);
}
