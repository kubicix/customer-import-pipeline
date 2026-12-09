using System.Net;

namespace CustomerImport.Web.Services;

/// <summary>A failed API call. Message is already the Turkish text to show the user; Code is the API's error code.</summary>
public sealed class ApiException : Exception
{
    public ApiException()
    {
    }

    public ApiException(string message)
        : base(message)
    {
    }

    public ApiException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public ApiException(HttpStatusCode? statusCode, string? code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        Code = code;
    }

    /// <summary>Null when the API could not be reached at all.</summary>
    public HttpStatusCode? StatusCode { get; }

    public string? Code { get; }
}
