using CustomerImport.Application.Abstractions;
using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Imports;

/// <summary>
/// Read side of the imports: lists jobs, checks who may see a job, and builds the summary and error pages.
/// Query parameters are validated here, so every host that uses this service gets the same rules.
/// </summary>
public sealed class ImportQueryService(IImportJobRepository jobs, IImportErrorStore errors, ICurrentUser currentUser)
{
    private const int DefaultPage = 1;
    private const int DefaultPageSize = 20;
    private const int MaxPageSize = 100;
    private const int DefaultErrorLimit = 50;
    private const int MaxErrorLimit = 500;

    /// <summary>
    /// The one ownership check: an Admin sees every job, anyone else only the jobs they uploaded. Returns null
    /// both for an unknown id and for someone else's job, so a caller cannot tell which of the two it was.
    /// </summary>
    public async Task<ImportJob?> GetAuthorizedAsync(Guid id, CancellationToken ct)
    {
        var job = await jobs.FindAsync(id, ct);
        return job is not null && (currentUser.IsAdmin || job.UploadedBy == currentUser.Id) ? job : null;
    }

    public async Task<PagedResult<ImportJobDto>> ListAsync(string? status, int? page, int? pageSize, CancellationToken ct)
    {
        var pageNumber = page ?? DefaultPage;
        var size = pageSize ?? DefaultPageSize;
        if (pageNumber < 1)
        {
            throw new InvalidQueryException(QueryErrorCodes.INVALID_PAGE, "Sayfa numarası en az 1 olmalıdır.");
        }

        if (size is < 1 or > MaxPageSize)
        {
            throw new InvalidQueryException(
                QueryErrorCodes.INVALID_PAGE_SIZE, $"Sayfa boyutu 1 ile {MaxPageSize} arasında olmalıdır.");
        }

        // The repository computes Skip((page - 1) * pageSize) in int; a larger offset would overflow there.
        if ((long)(pageNumber - 1) * size > int.MaxValue)
        {
            throw new InvalidQueryException(QueryErrorCodes.INVALID_PAGE, "Sayfa numarası çok büyük.");
        }

        // An empty value ("?status=") means "no filter", like a missing one.
        ImportStatus? statusFilter = string.IsNullOrEmpty(status)
            ? null
            : ParseName<ImportStatus>(status, QueryErrorCodes.INVALID_STATUS, "Geçersiz durum değeri.");

        // An Operator only ever sees their own jobs; an Admin sees all of them.
        Guid? uploadedBy = currentUser.IsAdmin ? null : currentUser.Id;
        var result = await jobs.ListAsync(new ImportListFilter(statusFilter, pageNumber, size, uploadedBy), ct);

        return new PagedResult<ImportJobDto>(
            result.Items.Select(ImportJobDto.From).ToList(), result.Page, result.PageSize, result.TotalCount);
    }

    /// <summary>The job must already be authorized (see <see cref="GetAuthorizedAsync"/>).</summary>
    public async Task<ImportSummaryDto> GetSummaryAsync(ImportJob job, CancellationToken ct)
    {
        double? durationSeconds = job.StartedAt is { } started && job.CompletedAt is { } completed
            ? (completed - started).TotalSeconds
            : null;
        double? rowsPerSecond = durationSeconds is > 0 ? job.ProcessedRows / durationSeconds : null;
        var successRate = job.ProcessedRows == 0
            ? 0m
            : Math.Round(job.SuccessRows * 100m / job.ProcessedRows, 1, MidpointRounding.AwayFromZero);

        var breakdown = await errors.CountByCodeAsync(job.Id, ct);
        return new ImportSummaryDto(ImportJobDto.From(job), durationSeconds, rowsPerSecond, successRate, breakdown);
    }

    /// <summary>The job must already be authorized (see <see cref="GetAuthorizedAsync"/>).</summary>
    public Task<ErrorPage> ListErrorsAsync(ImportJob job, string? type, int? cursor, int? limit, CancellationToken ct)
    {
        var afterRowNumber = cursor ?? 0;
        var pageSize = limit ?? DefaultErrorLimit;
        if (pageSize is < 1 or > MaxErrorLimit)
        {
            throw new InvalidQueryException(
                QueryErrorCodes.INVALID_LIMIT, $"Limit 1 ile {MaxErrorLimit} arasında olmalıdır.");
        }

        if (afterRowNumber < 0)
        {
            throw new InvalidQueryException(QueryErrorCodes.INVALID_CURSOR, "İmleç negatif olamaz.");
        }

        RowErrorType? typeFilter = string.IsNullOrEmpty(type)
            ? null
            : ParseName<RowErrorType>(type, QueryErrorCodes.INVALID_ERROR_TYPE, "Hata türü Validation veya Duplicate olmalıdır.");

        return errors.ListAsync(job.Id, typeFilter, afterRowNumber, pageSize, ct);
    }

    // Matches the enum member names only. Enum.TryParse would also accept numbers ("1") and lists ("Pending,Failed").
    private static T ParseName<T>(string value, string code, string message) where T : struct, Enum
    {
        foreach (var name in Enum.GetNames<T>())
        {
            if (string.Equals(name, value, StringComparison.OrdinalIgnoreCase))
            {
                return Enum.Parse<T>(name);
            }
        }

        throw new InvalidQueryException(code, message);
    }
}
