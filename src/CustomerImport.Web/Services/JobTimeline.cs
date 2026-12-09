using CustomerImport.Web.Contracts;

namespace CustomerImport.Web.Services;

/// <summary>One moment of a job's life. At is null until it has happened.</summary>
public sealed record TimelineStep(string Label, DateTimeOffset? At, bool Failed);

/// <summary>The uploaded → started → finished moments the detail page shows above the figures.</summary>
public static class JobTimeline
{
    public static IReadOnlyList<TimelineStep> For(ImportJobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var failed = string.Equals(job.Status, ImportStatus.Failed, StringComparison.Ordinal);
        return
        [
            new TimelineStep("Yüklendi", job.UploadedAt, false),
            new TimelineStep("İşlem başladı", job.StartedAt, false),
            new TimelineStep(failed ? "Başarısız oldu" : "Bitti", job.CompletedAt, failed),
        ];
    }

    /// <summary>The instants that exist, for <see cref="BrowserTime.PrepareAsync"/>.</summary>
    public static IEnumerable<DateTimeOffset> Instants(ImportJobDto job) =>
        For(job).Where(step => step.At is not null).Select(step => step.At!.Value);
}
