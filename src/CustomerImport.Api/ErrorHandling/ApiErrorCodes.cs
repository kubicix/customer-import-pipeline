namespace CustomerImport.Api.ErrorHandling;

/// <summary>
/// Machine-readable "code" values the Api itself decides (upload and query codes live in the Application layer).
/// Every ProblemDetails carries one: an explicit code where the cause is specific, otherwise the one for its status.
/// </summary>
public static class ApiErrorCodes
{
    public const string InternalError = "INTERNAL_ERROR";
    public const string BadRequest = "BAD_REQUEST";
    public const string InvalidMultipart = "INVALID_MULTIPART";
    public const string JobNotFound = "JOB_NOT_FOUND";
    public const string UnsupportedMediaType = "UNSUPPORTED_MEDIA_TYPE";
    public const string CredentialsRequired = "CREDENTIALS_REQUIRED";
    public const string Unauthorized = "UNAUTHORIZED";
    public const string Forbidden = "FORBIDDEN";
    public const string NotFound = "NOT_FOUND";
    public const string MethodNotAllowed = "METHOD_NOT_ALLOWED";
    public const string TooManyRequests = "TOO_MANY_REQUESTS";

    /// <summary>The default code of a status, for responses that set none (framework 404/405, 401 challenge, 429 ...).</summary>
    public static string ForStatus(int status) => status switch
    {
        StatusCodes.Status400BadRequest => BadRequest,
        StatusCodes.Status401Unauthorized => Unauthorized,
        StatusCodes.Status403Forbidden => Forbidden,
        StatusCodes.Status404NotFound => NotFound,
        StatusCodes.Status405MethodNotAllowed => MethodNotAllowed,
        StatusCodes.Status415UnsupportedMediaType => UnsupportedMediaType,
        StatusCodes.Status429TooManyRequests => TooManyRequests,
        StatusCodes.Status500InternalServerError => InternalError,
        _ => $"HTTP_{status}",
    };
}
