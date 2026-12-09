using CustomerImport.Web.Contracts;

namespace CustomerImport.Web.Services;

/// <summary>How often the job list asks the Api again (polling only: the backend has no push channel).</summary>
public static class ImportPolling
{
    public static readonly TimeSpan WhileActive = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan WhenIdle = TimeSpan.FromSeconds(15);

    public static TimeSpan IntervalFor(IEnumerable<ImportJobDto> jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        return jobs.Any(job => ImportStatus.IsActive(job.Status)) ? WhileActive : WhenIdle;
    }
}
