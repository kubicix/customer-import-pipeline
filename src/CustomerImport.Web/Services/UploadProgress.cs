namespace CustomerImport.Web.Services;

/// <summary>What the drop zone offers for a given upload progress (whole percent, 100 = every byte sent).</summary>
public static class UploadProgress
{
    /// <summary>
    /// Cancelling only makes sense while bytes are still going out. At 100 % the Api may already have committed the job,
    /// so aborting then would report "cancelled" for an import that goes ahead anyway.
    /// </summary>
    public static bool CanCancel(int percent) => percent < 100;
}
