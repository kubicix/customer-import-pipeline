namespace CustomerImport.Application.Imports;

/// <summary>Reasons a read request is refused because of its query parameters. The value always equals the name.</summary>
public static class QueryErrorCodes
{
    public const string INVALID_PAGE = "INVALID_PAGE";
    public const string INVALID_PAGE_SIZE = "INVALID_PAGE_SIZE";
    public const string INVALID_STATUS = "INVALID_STATUS";
    public const string INVALID_LIMIT = "INVALID_LIMIT";
    public const string INVALID_ERROR_TYPE = "INVALID_ERROR_TYPE";
    public const string INVALID_CURSOR = "INVALID_CURSOR";
    public const string INVALID_DELIMITER = "INVALID_DELIMITER";
}
