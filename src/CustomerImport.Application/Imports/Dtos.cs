using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Imports;

/// <summary>An import job as the Api returns it. Status is the enum name ("Pending", "Completed", ...).</summary>
public sealed record ImportJobDto(
    Guid Id,
    string JobNumber,
    string FileName,
    long FileSizeBytes,
    string Status,
    int? TotalRows,
    int ProcessedRows,
    int SuccessRows,
    int FailedRows,
    int DuplicateRows,
    decimal ProgressPercent,
    string? FailureCode,
    string? FailureReason,
    DateTimeOffset UploadedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt)
{
    public static ImportJobDto From(ImportJob job) => new(
        job.Id,
        job.JobNumber,
        job.OriginalFileName,
        job.FileSizeBytes,
        job.Status.ToString(),
        job.TotalRows,
        job.ProcessedRows,
        job.SuccessRows,
        job.FailedRows,
        job.DuplicateRows,
        job.ProgressPercent,
        job.FailureCode,
        job.FailureReason,
        job.UploadedAt,
        job.StartedAt,
        job.CompletedAt);
}

/// <summary>One page of a list. Page is 1-based; TotalCount counts every item that matches, on all pages.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, long TotalCount);

/// <summary>Which jobs to list. A null Status or UploadedBy means "any".</summary>
public sealed record ImportListFilter(ImportStatus? Status, int Page, int PageSize, Guid? UploadedBy);

/// <summary>One rejected CSV row. ErrorType is the enum name ("Validation", "Duplicate"); RawData is the original line.</summary>
public sealed record ImportRowErrorDto(
    int RowNumber,
    string ErrorType,
    IReadOnlyList<string> ErrorCodes,
    string ErrorMessage,
    string RawData);

/// <summary>One page of row errors. NextCursor is the last RowNumber on this page, or null when no error follows it.</summary>
public sealed record ErrorPage(IReadOnlyList<ImportRowErrorDto> Items, int? NextCursor);

/// <summary>How many rejected rows carry this error code (a row with two codes counts once for each).</summary>
public sealed record ErrorCodeCount(string Code, long Count);

/// <summary>The result of one import in numbers. Duration and speed are null until the job has a start and an end.</summary>
public sealed record ImportSummaryDto(
    ImportJobDto Job,
    double? DurationSeconds,
    double? RowsPerSecond,
    decimal SuccessRatePercent,
    IReadOnlyList<ErrorCodeCount> ErrorBreakdown);
