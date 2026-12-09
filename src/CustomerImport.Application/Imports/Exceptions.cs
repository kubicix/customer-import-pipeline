namespace CustomerImport.Application.Imports;

/// <summary>
/// The file as a whole cannot be read (bad header, empty, wrong encoding). Code is one of ImportFailureCodes;
/// the message is Turkish, shown to the user, and never contains row contents.
/// </summary>
public sealed class CsvFormatException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// The worker no longer owns the job: its lease expired and another worker claimed it, or the job was finished.
/// The worker must stop touching the job; the new owner continues from the last checkpoint.
/// </summary>
public sealed class LeaseLostException(Guid jobId) : Exception($"Lease on import job {jobId} was lost.")
{
    public Guid JobId { get; } = jobId;
}

/// <summary>An upload grew past the size limit while it was being stored; the partial file is already removed.</summary>
public sealed class FileTooLargeException(long maxBytes) : Exception($"The file is larger than the limit of {maxBytes} bytes.")
{
    public long MaxBytes { get; } = maxBytes;
}

/// <summary>
/// The upload is refused before a job is created (wrong file type, empty file, unreadable header). Code is one of
/// UploadErrorCodes or ImportFailureCodes; the message is Turkish and shown to the user. The Api answers 400.
/// </summary>
public sealed class InvalidUploadException(string code, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string Code { get; } = code;
}

/// <summary>
/// A query parameter of a read endpoint is out of range or not a known value. Code is one of QueryErrorCodes;
/// the message is Turkish and shown to the user. The Api answers 400.
/// </summary>
public sealed class InvalidQueryException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
