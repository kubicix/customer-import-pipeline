namespace CustomerImport.Web.Contracts;

// The JSON shapes of docs/api.md, declared here on purpose: the Web project depends on the HTTP contract,
// not on the Api's code. Property names map to the camelCase fields by System.Text.Json's web defaults.

/// <summary>Body of POST /api/v1/auth/login.</summary>
public sealed record LoginRequest(string UserName, string Password);

/// <summary>200 answer of POST /api/v1/auth/login. The user name is not echoed back; the caller keeps what it sent.</summary>
public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresAt, string Role);

/// <summary>An import job. Status is one of Pending, Processing, Completed, PartiallyCompleted, Failed.</summary>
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
    DateTimeOffset? CompletedAt);

/// <summary>One page of GET /api/v1/imports. Page is 1-based; TotalCount counts every match on all pages.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, long TotalCount);

/// <summary>How many rejected rows carry this code (a row with two codes counts once for each).</summary>
public sealed record ErrorCodeCount(string Code, long Count);

/// <summary>GET /api/v1/imports/{id}/summary. Duration and speed are null until the job has started and ended.</summary>
public sealed record ImportSummaryDto(
    ImportJobDto Job,
    double? DurationSeconds,
    double? RowsPerSecond,
    decimal SuccessRatePercent,
    IReadOnlyList<ErrorCodeCount> ErrorBreakdown);

/// <summary>One rejected CSV row. ErrorType is Validation or Duplicate; RawData is the original line.</summary>
public sealed record ImportRowErrorDto(
    int RowNumber,
    string ErrorType,
    IReadOnlyList<string> ErrorCodes,
    string ErrorMessage,
    string RawData);

/// <summary>GET /api/v1/imports/{id}/errors. NextCursor is null when no further page exists.</summary>
public sealed record ErrorPage(IReadOnlyList<ImportRowErrorDto> Items, int? NextCursor);

/// <summary>The fields of an RFC 9457 ProblemDetails body the UI reads. Code is the stable contract.</summary>
public sealed record ProblemBody(string? Code, string? Title, string? Detail);
