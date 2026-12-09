using System.Runtime.CompilerServices;
using CustomerImport.Application.Abstractions;
using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;
using CustomerImport.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace CustomerImport.Infrastructure.Persistence;

public sealed class ImportErrorStore(AppDbContext db) : IImportErrorStore
{
    // The job's errors, grouped by every code in error_codes (a row with two codes counts once per code).
    // Column names are lower case, so they need no quotes and match the properties of CodeCountRow.
    private const string CountByCodeSql = """
        SELECT code, count(*) AS count
        FROM import_row_errors, unnest(error_codes) AS code
        WHERE job_id = {0}
        GROUP BY code
        ORDER BY count(*) DESC, code
        """;

    private const int StreamSliceSize = 1000;

    public async Task<ErrorPage> ListAsync(
        Guid jobId, RowErrorType? type, int afterRowNumber, int limit, CancellationToken ct)
    {
        var query = db.ImportRowErrors.AsNoTracking().Where(e => e.JobId == jobId && e.RowNumber > afterRowNumber);
        if (type is { } errorType)
        {
            query = query.Where(e => e.ErrorType == errorType);
        }

        // Keyset paging: ux_import_row_errors_job_row (job_id, row_number) is read in order from the cursor on.
        // One row more than the limit is read only to learn whether another page exists.
        var rows = await query
            .OrderBy(e => e.RowNumber)
            .Take(limit + 1)
            .ToListAsync(ct);

        var hasMore = rows.Count > limit;
        var items = rows.Take(limit).Select(ToDto).ToList();
        return new ErrorPage(items, hasMore ? items[^1].RowNumber : null);
    }

    // The report is read in slices with the same keyset query as ListAsync, so every slice is an index range scan
    // (ux_import_row_errors_job_row) with no sort, and no connection stays open while a slow client downloads.
    // Memory holds one slice at a time, never the whole job.
    public async IAsyncEnumerable<ImportRowErrorDto> StreamAsync(Guid jobId, [EnumeratorCancellation] CancellationToken ct)
    {
        var lastRowNumber = 0;
        while (true)
        {
            var afterRowNumber = lastRowNumber;
            var slice = await db.ImportRowErrors
                .AsNoTracking()
                .Where(e => e.JobId == jobId && e.RowNumber > afterRowNumber)
                .OrderBy(e => e.RowNumber)
                .Take(StreamSliceSize)
                .ToListAsync(ct);

            foreach (var row in slice)
            {
                yield return ToDto(row);
            }

            // A short slice is the last one.
            if (slice.Count < StreamSliceSize)
            {
                yield break;
            }

            lastRowNumber = slice[^1].RowNumber;
        }
    }

    public async Task<IReadOnlyList<ErrorCodeCount>> CountByCodeAsync(Guid jobId, CancellationToken ct)
    {
        var rows = await db.Database.SqlQueryRaw<CodeCountRow>(CountByCodeSql, jobId).ToListAsync(ct);
        return rows.Select(r => new ErrorCodeCount(r.Code, r.Count)).ToList();
    }

    private static ImportRowErrorDto ToDto(ImportRowError row) =>
        new(row.RowNumber, row.ErrorType.ToString(), row.ErrorCodes, row.ErrorMessage, row.RawData);

    // The shape of one CountByCodeSql row; EF fills it by column name.
    private sealed class CodeCountRow
    {
        public string Code { get; set; } = string.Empty;
        public long Count { get; set; }
    }
}
