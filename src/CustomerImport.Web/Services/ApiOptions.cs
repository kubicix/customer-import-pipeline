namespace CustomerImport.Web.Services;

/// <summary>Where the Api lives, seen from two places (configuration section "Api").</summary>
public sealed class ApiOptions
{
    public const string SectionName = "Api";

    /// <summary>Used by this server (ImportApiClient); inside compose http://api:8080.</summary>
    public Uri? InternalBaseUrl { get; set; }

    /// <summary>
    /// Used by the browser for uploads and downloads (JS calls the Api directly, never through the circuit);
    /// in compose http://localhost:${API_PORT}. Ends with "/", so relative paths ("api/v1/imports") append.
    /// </summary>
    public Uri? PublicBaseUrl { get; set; }
}
