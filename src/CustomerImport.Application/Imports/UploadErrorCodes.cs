namespace CustomerImport.Application.Imports;

/// <summary>
/// Reasons an upload is refused before a job exists. The value always equals the name. An empty file reuses
/// ImportFailureCodes.EMPTY_FILE, and a bad header reuses the reader's codes, so one problem has one code everywhere.
/// </summary>
public static class UploadErrorCodes
{
    public const string FILE_REQUIRED = "FILE_REQUIRED";
    public const string UNSUPPORTED_FILE_TYPE = "UNSUPPORTED_FILE_TYPE";
    public const string FILE_TOO_LARGE = "FILE_TOO_LARGE";
}
