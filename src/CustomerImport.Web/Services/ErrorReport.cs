namespace CustomerImport.Web.Services;

/// <summary>The outcome text of a failed report download: what to show and whether the session is over.</summary>
public sealed record ReportFailure(string Message, bool SessionExpired);

/// <summary>
/// What the page needs to know about the CSV error report that download.js fetches straight from the Api: the
/// delimiter choices of docs/api.md, the file name (the Api's Content-Disposition is not readable cross-origin) and
/// the Turkish text for each failure status download.js reports.
/// </summary>
public static class ErrorReport
{
    public const string DefaultDelimiter = "semicolon";

    /// <summary>The `delimiter` values of the export endpoint; semicolon first because Turkish Excel splits cells on it.</summary>
    public static IReadOnlyList<(string Value, string Label)> Delimiters { get; } =
    [
        (DefaultDelimiter, "Noktalı virgülle ayrılmış (Excel için)"),
        ("comma", "Virgülle ayrılmış"),
    ];

    /// <summary>"hatalar-IMP-20261201-000007.csv"; anything that could act as a path or quote becomes "_".</summary>
    public static string FileName(string jobNumber)
    {
        var safe = new string([.. jobNumber.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' ? c : '_')]);
        return "hatalar-" + (safe.Length == 0 ? "rapor" : safe) + ".csv";
    }

    /// <summary>
    /// What to say about a finished job without error rows. A failed job never read its rows (or stopped early), so
    /// "no errors" there must not read like a clean result; the failure box above carries the reason.
    /// </summary>
    public static (string Title, string Text, string ReportHint) NoErrors(string status) =>
        string.Equals(status, ImportStatus.Failed, StringComparison.Ordinal)
            ? ("Satır hatası kaydedilmedi",
               "Dosya işlenemediği için satır hatası kaydedilmedi.",
               "Dosya işlenemediği için satır hatası kaydedilmedi; indirilecek rapor yok.")
            : ("Hatalı satır yok",
               "Bu işte reddedilen ya da mükerrer çıkan satır bulunmuyor.",
               "Bu işte hatalı ya da mükerrer satır olmadığı için indirilecek rapor yok.");

    /// <summary>download.js reports the HTTP status of the answer, or 0 when no answer came (network, CORS).</summary>
    public static ReportFailure FailureFor(int status) => status switch
    {
        401 => new ReportFailure(ApiErrorMessages.SessionExpired, true),
        0 => new ReportFailure(ApiErrorMessages.Unreachable, false),
        404 => new ReportFailure(ApiErrorMessages.For("JOB_NOT_FOUND", null), false),
        429 => new ReportFailure(ApiErrorMessages.For("TOO_MANY_REQUESTS", null), false),
        >= 500 => new ReportFailure(ApiErrorMessages.For("INTERNAL_ERROR", null), false),
        _ => new ReportFailure(ApiErrorMessages.Generic, false),
    };
}
