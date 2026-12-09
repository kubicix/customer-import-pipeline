namespace CustomerImport.Application.Imports;

/// <summary>
/// One slice of a file, written in one transaction. LastRowNumber becomes the job's checkpoint when it commits,
/// so a resumed job continues after it.
/// </summary>
public sealed record ImportBatch(int LastRowNumber, IReadOnlyList<ValidCustomer> Valid, IReadOnlyList<RejectedRow> Rejected);
