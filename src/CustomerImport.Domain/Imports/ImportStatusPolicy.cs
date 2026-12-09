namespace CustomerImport.Domain.Imports;

public static class ImportStatusPolicy
{
    /// <summary>
    /// Status of a file that was read to the end. Rejected rows are not a system failure,
    /// so even a file with zero successful rows ends PartiallyCompleted, never Failed.
    /// </summary>
    public static ImportStatus ResolveFinal(int successRows, int failedRows, int duplicateRows)
    {
        return failedRows + duplicateRows == 0
            ? ImportStatus.Completed
            : ImportStatus.PartiallyCompleted;
    }
}
