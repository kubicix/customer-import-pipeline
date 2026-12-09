using MudBlazor;

namespace CustomerImport.Web.Services;

/// <summary>
/// What the UI shows for each job status of docs/api.md: a Turkish label, an icon and a style key. The status is
/// always written out next to its icon, so colour never carries the meaning alone.
/// </summary>
public static class ImportStatus
{
    public const string Pending = "Pending";
    public const string Processing = "Processing";
    public const string Completed = "Completed";
    public const string PartiallyCompleted = "PartiallyCompleted";
    public const string Failed = "Failed";

    /// <summary>Every status, in the order the filter lists them.</summary>
    public static IReadOnlyList<string> All { get; } = [Pending, Processing, Completed, PartiallyCompleted, Failed];

    /// <summary>A job the worker has not finished: the list keeps refreshing quickly while one is on screen.</summary>
    public static bool IsActive(string status) =>
        string.Equals(status, Pending, StringComparison.Ordinal) || string.Equals(status, Processing, StringComparison.Ordinal);

    public static string Label(string status) => status switch
    {
        Pending => "Bekliyor",
        Processing => "İşleniyor",
        Completed => "Tamamlandı",
        PartiallyCompleted => "Kısmen tamamlandı",
        Failed => "Başarısız",
        _ => status,
    };

    public static string Icon(string status) => status switch
    {
        Pending => Icons.Material.Outlined.Schedule,
        Processing => Icons.Material.Filled.Sync,
        Completed => Icons.Material.Filled.CheckCircle,
        PartiallyCompleted => Icons.Material.Filled.WarningAmber,
        Failed => Icons.Material.Filled.Cancel,
        _ => Icons.Material.Outlined.HelpOutline,
    };

    /// <summary>Lower-case CSS modifier (status-processing, ip-failed, ...); unknown statuses share "unknown".</summary>
    public static string Key(string status) => status switch
    {
        Pending => "pending",
        Processing => "processing",
        Completed => "completed",
        PartiallyCompleted => "partial",
        Failed => "failed",
        _ => "unknown",
    };
}
