namespace CustomerImport.Domain.Imports;

/// <summary>
/// Read model of one import. Status changes happen only in SQL (the queue and the batch writer),
/// so there are no mutation methods here. The private setters and parameterless constructor are for EF Core.
/// </summary>
public sealed class ImportJob
{
    private ImportJob()
    {
    }

    public Guid Id { get; private set; }
    public string JobNumber { get; private set; } = string.Empty;
    public string OriginalFileName { get; private set; } = string.Empty;
    public string StoredFileName { get; private set; } = string.Empty;
    public long FileSizeBytes { get; private set; }
    public string ContentSha256 { get; private set; } = string.Empty;
    public ImportStatus Status { get; private set; }
    public int? TotalRows { get; private set; }
    public int ProcessedRows { get; private set; }
    public int SuccessRows { get; private set; }
    public int FailedRows { get; private set; }
    public int DuplicateRows { get; private set; }

    /// <summary>Row number of the last committed record. Header is row 1, so a new job starts at 1.</summary>
    public int LastCommittedRow { get; private set; }

    public string? FailureCode { get; private set; }
    public string? FailureReason { get; private set; }
    public int AttemptCount { get; private set; }
    public string? LockedBy { get; private set; }
    public DateTimeOffset? LeaseExpiresAt { get; private set; }
    public Guid UploadedBy { get; private set; }
    public DateTimeOffset UploadedAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }

    public decimal ProgressPercent
    {
        get
        {
            if (TotalRows is null or 0)
            {
                return 0;
            }

            var percent = Math.Round(ProcessedRows * 100m / TotalRows.Value, 1, MidpointRounding.AwayFromZero);
            return Math.Min(percent, 100m);
        }
    }

    public bool IsTerminal =>
        Status is ImportStatus.Completed or ImportStatus.PartiallyCompleted or ImportStatus.Failed;

    public static ImportJob Create(
        Guid id,
        string jobNumber,
        string originalFileName,
        string storedFileName,
        long fileSizeBytes,
        string contentSha256,
        Guid uploadedBy,
        DateTimeOffset now)
    {
        return new ImportJob
        {
            Id = id,
            JobNumber = jobNumber,
            OriginalFileName = originalFileName,
            StoredFileName = storedFileName,
            FileSizeBytes = fileSizeBytes,
            ContentSha256 = contentSha256,
            Status = ImportStatus.Pending,
            LastCommittedRow = 1,
            UploadedBy = uploadedBy,
            UploadedAt = now,
        };
    }
}
