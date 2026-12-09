using CustomerImport.Web.Contracts;
using CustomerImport.Web.Services;

namespace CustomerImport.UnitTests.Web;

public sealed class JobTimelineTests
{
    private static readonly DateTimeOffset _uploaded = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Finished_job_has_all_three_moments()
    {
        var job = Job("PartiallyCompleted", started: _uploaded.AddSeconds(2), completed: _uploaded.AddSeconds(5));

        var steps = JobTimeline.For(job);

        Assert.Equal(["Yüklendi", "İşlem başladı", "Bitti"], steps.Select(s => s.Label));
        Assert.Equal<DateTimeOffset?>([_uploaded, _uploaded.AddSeconds(2), _uploaded.AddSeconds(5)], steps.Select(s => s.At));
        Assert.All(steps, s => Assert.False(s.Failed));
    }

    [Fact]
    public void Queued_job_has_only_the_upload_moment()
    {
        var steps = JobTimeline.For(Job("Pending"));

        Assert.Equal(_uploaded, steps[0].At);
        Assert.Null(steps[1].At);
        Assert.Null(steps[2].At);
    }

    [Fact]
    public void Running_job_has_started_but_not_ended()
    {
        var steps = JobTimeline.For(Job("Processing", started: _uploaded.AddSeconds(1)));

        Assert.NotNull(steps[1].At);
        Assert.Null(steps[2].At);
    }

    [Fact]
    public void Failed_job_names_its_last_step_as_a_failure()
    {
        var steps = JobTimeline.For(Job("Failed", started: _uploaded.AddSeconds(1), completed: _uploaded.AddSeconds(2)));

        Assert.Equal("Başarısız oldu", steps[2].Label);
        Assert.True(steps[2].Failed);
        Assert.False(steps[0].Failed);
    }

    [Fact]
    public void Every_moment_that_has_a_time_can_be_handed_to_the_clock_formatter()
    {
        var job = Job("Completed", started: _uploaded.AddSeconds(1), completed: _uploaded.AddSeconds(2));

        Assert.Equal(3, JobTimeline.Instants(job).Count());
        Assert.Single(JobTimeline.Instants(Job("Pending")));
    }

    private static ImportJobDto Job(string status, DateTimeOffset? started = null, DateTimeOffset? completed = null) =>
        ImportStatusTests.Job(status) with { UploadedAt = _uploaded, StartedAt = started, CompletedAt = completed };
}
