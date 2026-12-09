using System.ComponentModel.DataAnnotations;

namespace CustomerImport.Application.Imports;

/// <summary>
/// Settings of the import pipeline, bound from the "Import" configuration section. The hosts validate them at
/// startup (attributes here, the TimeSpans in the host), so a bad value stops the process instead of a job.
/// </summary>
public sealed class ImportOptions
{
    public const string SectionName = "Import";

    /// <summary>Rows written per transaction (one batch = one commit = one checkpoint).</summary>
    [Range(1, 100_000)]
    public int BatchSize { get; set; } = 5000;

    /// <summary>Largest accepted upload; larger bodies are rejected with 413.</summary>
    [Range(1, long.MaxValue)]
    public long MaxFileSizeBytes { get; set; } = 524_288_000;

    /// <summary>Jobs one worker process runs at the same time.</summary>
    [Range(1, 64)]
    public int MaxConcurrentJobs { get; set; } = 2;

    /// <summary>How long a claim stays valid without renewal; every batch commit extends it.</summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Claims a job may receive before it is failed with MAX_ATTEMPTS_EXCEEDED.</summary>
    [Range(1, 10)]
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Wait between two claim attempts when the queue was empty.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Directory where uploaded files are stored.</summary>
    [Required]
    public string StoragePath { get; set; } = "/data/uploads";
}
