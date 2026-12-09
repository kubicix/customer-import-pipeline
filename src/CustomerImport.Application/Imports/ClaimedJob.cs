namespace CustomerImport.Application.Imports;

/// <summary>
/// A job owned by one worker. WorkerId and Attempt are the fencing token: every later write on the job
/// must match both, so a worker whose lease was taken over can no longer change it.
/// </summary>
public sealed record ClaimedJob(
    Guid Id,
    string JobNumber,
    string StoredFileName,
    string WorkerId,
    int Attempt,
    int LastCommittedRow,
    int? TotalRows);
