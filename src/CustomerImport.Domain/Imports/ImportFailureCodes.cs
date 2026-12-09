namespace CustomerImport.Domain.Imports;

/// <summary>Reasons a whole file could not be processed to the end. The value always equals the name.</summary>
public static class ImportFailureCodes
{
    public const string INVALID_HEADER = "INVALID_HEADER";
    public const string EMPTY_FILE = "EMPTY_FILE";
    public const string INVALID_ENCODING = "INVALID_ENCODING";
    public const string MAX_ATTEMPTS_EXCEEDED = "MAX_ATTEMPTS_EXCEEDED";
    public const string FILE_MISSING = "FILE_MISSING";
    public const string RECORD_TOO_LARGE = "RECORD_TOO_LARGE";
}
