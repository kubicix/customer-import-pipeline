using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Abstractions;

/// <summary>Reads the rejected rows of an import. Read-only; the batch writer is the only one that writes them.</summary>
public interface IImportErrorStore
{
    /// <summary>
    /// Up to <paramref name="limit"/> errors with a row number greater than <paramref name="afterRowNumber"/>,
    /// in row order (keyset paging). A null <paramref name="type"/> means both types.
    /// </summary>
    Task<ErrorPage> ListAsync(Guid jobId, RowErrorType? type, int afterRowNumber, int limit, CancellationToken ct);

    /// <summary>Every error of the job in row order, read row by row: the whole report is never held in memory.</summary>
    IAsyncEnumerable<ImportRowErrorDto> StreamAsync(Guid jobId, CancellationToken ct);

    /// <summary>Error codes with their row counts, most frequent first, ties by code.</summary>
    Task<IReadOnlyList<ErrorCodeCount>> CountByCodeAsync(Guid jobId, CancellationToken ct);
}
