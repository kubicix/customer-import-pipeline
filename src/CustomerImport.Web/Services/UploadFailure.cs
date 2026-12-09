using System.Text.Json;
using CustomerImport.Web.Contracts;

namespace CustomerImport.Web.Services;

/// <summary>
/// The Turkish text for an upload that the browser could not complete, built from what upload.js reports: the HTTP
/// status (0 when the connection broke) and the raw response body. Chosen by status and error code, never by title.
/// </summary>
public sealed record UploadFailure(string Message, bool SessionExpired)
{
    // Kestrel resets the connection when the body passes its hard limit, so the browser sees no response at all.
    public const string Interrupted = "Yükleme kesildi: dosya çok büyük olabilir veya bağlantı koptu.";

    // The browser cannot read Retry-After across origins, so the wait is stated in general terms.
    public const string TooManyUploads = "Çok fazla yükleme denemesi. Bir dakika sonra tekrar deneyin.";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public static UploadFailure From(int status, string? responseBody)
    {
        switch (status)
        {
            case 0:
                return new UploadFailure(Interrupted, false);
            case 401:
                return new UploadFailure(ApiErrorMessages.SessionExpired, true);
            case 429:
                return new UploadFailure(TooManyUploads, false);
        }

        var problem = TryReadProblem(responseBody);
        var code = problem?.Code ?? (status == 413 ? "FILE_TOO_LARGE" : null);
        return new UploadFailure(ApiErrorMessages.For(code, problem?.Detail), false);
    }

    private static ProblemBody? TryReadProblem(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ProblemBody>(body, _json);
        }
        catch (JsonException)
        {
            // A proxy's HTML error page, or any other body that is not a problem document.
            return null;
        }
    }
}
