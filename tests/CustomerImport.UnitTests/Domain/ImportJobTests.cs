using System.Reflection;
using CustomerImport.Domain.Imports;
using CustomerImport.Domain.Users;

namespace CustomerImport.UnitTests.Domain;

public class ImportJobTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

    private static ImportJob NewJob() =>
        ImportJob.Create(Guid.NewGuid(), "IMP-20261130-0001", "customers.csv", "stored.csv", 1024, "abc123", Guid.NewGuid(), _now);

    private static ImportJob WithCounters(int? total, int processed)
    {
        var job = NewJob();
        typeof(ImportJob).GetProperty(nameof(ImportJob.TotalRows))!.SetValue(job, total);
        typeof(ImportJob).GetProperty(nameof(ImportJob.ProcessedRows))!.SetValue(job, processed);
        return job;
    }

    [Fact]
    public void Create_starts_pending_with_zero_counters()
    {
        var uploadedBy = Guid.NewGuid();
        var job = ImportJob.Create(Guid.NewGuid(), "IMP-1", "customers.csv", "stored.csv", 1024, "abc123", uploadedBy, _now);

        Assert.Equal(ImportStatus.Pending, job.Status);
        Assert.Null(job.TotalRows);
        Assert.Equal(0, job.ProcessedRows);
        Assert.Equal(0, job.SuccessRows);
        Assert.Equal(0, job.FailedRows);
        Assert.Equal(0, job.DuplicateRows);
        Assert.Equal(1, job.LastCommittedRow); // 1 = header row
        Assert.Equal(0, job.AttemptCount);
        Assert.Equal(uploadedBy, job.UploadedBy);
        Assert.Equal(_now, job.UploadedAt);
        Assert.Null(job.StartedAt);
        Assert.Null(job.CompletedAt);
        Assert.False(job.IsTerminal);
    }

    [Theory]
    [InlineData(null, 0, 0)]
    [InlineData(0, 0, 0)]
    [InlineData(200, 50, 25.0)]
    [InlineData(3, 1, 33.3)]
    [InlineData(3, 2, 66.7)]
    [InlineData(10, 11, 100)]
    public void ProgressPercent_is_derived_from_counters(int? total, int processed, decimal expected)
    {
        Assert.Equal(expected, WithCounters(total, processed).ProgressPercent);
    }

    [Theory]
    [InlineData(ImportStatus.Pending, false)]
    [InlineData(ImportStatus.Processing, false)]
    [InlineData(ImportStatus.Completed, true)]
    [InlineData(ImportStatus.PartiallyCompleted, true)]
    [InlineData(ImportStatus.Failed, true)]
    public void IsTerminal_is_true_only_for_final_statuses(ImportStatus status, bool expected)
    {
        var job = NewJob();
        typeof(ImportJob).GetProperty(nameof(ImportJob.Status))!.SetValue(job, status);

        Assert.Equal(expected, job.IsTerminal);
    }

    [Fact]
    public void User_Create_sets_all_fields()
    {
        var id = Guid.NewGuid();
        var user = User.Create(id, "admin", "hash", Roles.Admin, _now);

        Assert.Equal(id, user.Id);
        Assert.Equal("admin", user.UserName);
        Assert.Equal("hash", user.PasswordHash);
        Assert.Equal(Roles.Admin, user.Role);
        Assert.Equal(_now, user.CreatedAt);
    }
}
