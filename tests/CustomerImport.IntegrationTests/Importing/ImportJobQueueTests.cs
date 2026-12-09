using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;
using CustomerImport.Domain.Users;
using CustomerImport.Infrastructure.Importing;
using CustomerImport.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CustomerImport.IntegrationTests.Importing;

[Collection("postgres")]
public sealed class ImportJobQueueTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset _firstUpload = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _leaseDuration = TimeSpan.FromMinutes(2);
    private const int MaxAttempts = 3;

    private PostgresImportJobQueue _queue = null!;
    private Guid? _userId;
    private int _jobCount;

    public async Task InitializeAsync()
    {
        await fixture.ResetAsync();
        _queue = new PostgresImportJobQueue(
            fixture.DataSource,
            Options.Create(new ImportOptions { LeaseDuration = _leaseDuration, MaxAttempts = MaxAttempts }));
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Claim_returns_oldest_pending_job_and_marks_it_processing()
    {
        // The newer job is inserted first, so the claim order can only come from ORDER BY uploaded_at.
        var newer = await SeedJobAsync(_firstUpload.AddMinutes(1));
        var older = await SeedJobAsync(_firstUpload);

        var claimed = await _queue.TryClaimAsync("worker-1", CancellationToken.None);

        Assert.NotNull(claimed);
        Assert.Equal(new ClaimedJob(older.Id, older.JobNumber, older.StoredFileName, "worker-1", 1, 1, null), claimed);

        var row = await ReadJobAsync(older.Id);
        Assert.Equal(ImportStatus.Processing, row.Status);
        Assert.Equal("worker-1", row.LockedBy);
        Assert.Equal(1, row.AttemptCount);
        Assert.NotNull(row.StartedAt);

        // Both values come from the same database now(), so the lease is exactly one lease duration long.
        Assert.Equal(row.StartedAt + _leaseDuration, row.LeaseExpiresAt);
        Assert.Equal(ImportStatus.Pending, (await ReadJobAsync(newer.Id)).Status);
    }

    [Fact]
    public async Task Claim_returns_null_when_queue_is_empty()
    {
        var claimed = await _queue.TryClaimAsync("worker-1", CancellationToken.None);

        Assert.Null(claimed);
    }

    [Fact]
    public async Task Twenty_concurrent_claims_on_one_job_yield_exactly_one_winner()
    {
        var job = await SeedJobAsync(_firstUpload);

        var results = await ClaimConcurrentlyAsync(workerCount: 20);

        var winner = Assert.Single(results, r => r is not null);
        Assert.Equal(job.Id, winner!.Id);

        var row = await ReadJobAsync(job.Id);
        Assert.Equal(winner.WorkerId, row.LockedBy);
        Assert.Equal(1, row.AttemptCount);
    }

    [Fact]
    public async Task Concurrent_workers_claim_distinct_jobs()
    {
        var jobIds = new HashSet<Guid>();
        for (var i = 0; i < 5; i++)
        {
            jobIds.Add((await SeedJobAsync(_firstUpload.AddSeconds(i))).Id);
        }

        var results = await ClaimConcurrentlyAsync(workerCount: 5);

        Assert.All(results, r => Assert.NotNull(r));
        Assert.Equal(jobIds, results.Select(r => r!.Id).ToHashSet());
    }

    [Fact]
    public async Task Expired_lease_is_reclaimed_with_incremented_attempt_and_preserved_checkpoint()
    {
        var job = await SeedJobAsync(_firstUpload);
        var first = await ClaimAsync("worker-a");
        await _queue.SetTotalRowsAsync(first, 10_000, CancellationToken.None);
        await CommitBatchAsync(job.Id, lastCommittedRow: 5001, success: 4990, failed: 6, duplicate: 4);
        await ExpireLeaseAsync(job.Id);

        var second = await ClaimAsync("worker-b");

        Assert.Equal(new ClaimedJob(job.Id, job.JobNumber, job.StoredFileName, "worker-b", 2, 5001, 10_000), second);

        var row = await ReadJobAsync(job.Id);
        Assert.Equal(ImportStatus.Processing, row.Status);
        Assert.Equal("worker-b", row.LockedBy);
        Assert.Equal((5000, 4990, 6, 4), (row.ProcessedRows, row.SuccessRows, row.FailedRows, row.DuplicateRows));
    }

    [Fact]
    public async Task Job_with_exhausted_attempts_and_expired_lease_is_failed_not_reclaimed()
    {
        var job = await SeedJobAsync(_firstUpload);
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            await ClaimAsync($"worker-{attempt}");
            await ExpireLeaseAsync(job.Id);
        }

        var claimed = await _queue.TryClaimAsync("worker-last", CancellationToken.None);

        Assert.Null(claimed);

        var row = await ReadJobAsync(job.Id);
        Assert.Equal(ImportStatus.Failed, row.Status);
        Assert.Equal(ImportFailureCodes.MAX_ATTEMPTS_EXCEEDED, row.FailureCode);
        Assert.False(string.IsNullOrWhiteSpace(row.FailureReason));
        Assert.Equal(MaxAttempts, row.AttemptCount);
        Assert.Null(row.LockedBy);
        Assert.Null(row.LeaseExpiresAt);
        Assert.NotNull(row.CompletedAt);
    }

    [Fact]
    public async Task Stale_worker_cannot_complete_after_lease_was_taken_over()
    {
        var job = await SeedJobAsync(_firstUpload);
        var stale = await ClaimAsync("worker-a");
        await ExpireLeaseAsync(job.Id);
        await ClaimAsync("worker-b");

        var completeError = await Assert.ThrowsAsync<LeaseLostException>(
            () => _queue.CompleteAsync(stale, CancellationToken.None));
        await Assert.ThrowsAsync<LeaseLostException>(
            () => _queue.FailAsync(stale, ImportFailureCodes.FILE_MISSING, "Dosya bulunamadı.", CancellationToken.None));

        Assert.Equal(job.Id, completeError.JobId);

        var row = await ReadJobAsync(job.Id);
        Assert.Equal(ImportStatus.Processing, row.Status);
        Assert.Equal("worker-b", row.LockedBy);
        Assert.Equal(2, row.AttemptCount);
    }

    [Fact]
    public async Task Release_returns_job_to_pending_without_consuming_an_attempt()
    {
        var job = await SeedJobAsync(_firstUpload);
        var claimed = await ClaimAsync("worker-a");
        await CommitBatchAsync(job.Id, lastCommittedRow: 5001, success: 5000, failed: 0, duplicate: 0);

        await _queue.ReleaseAsync(claimed, CancellationToken.None);

        var row = await ReadJobAsync(job.Id);
        Assert.Equal(ImportStatus.Pending, row.Status);
        Assert.Equal(0, row.AttemptCount);
        Assert.Null(row.LockedBy);
        Assert.Null(row.LeaseExpiresAt);
        Assert.Equal(5001, row.LastCommittedRow);

        var reclaimed = await ClaimAsync("worker-b");
        Assert.Equal(1, reclaimed.Attempt);
        Assert.Equal(5001, reclaimed.LastCommittedRow);
    }

    [Fact]
    public async Task Complete_resolves_status_from_counters()
    {
        var clean = await SeedJobAsync(_firstUpload);
        var withRejects = await SeedJobAsync(_firstUpload.AddSeconds(1));
        var cleanClaim = await ClaimAsync("worker-a");
        var rejectsClaim = await ClaimAsync("worker-b");
        await CommitBatchAsync(clean.Id, lastCommittedRow: 11, success: 10, failed: 0, duplicate: 0);
        await CommitBatchAsync(withRejects.Id, lastCommittedRow: 11, success: 8, failed: 1, duplicate: 1);

        await _queue.CompleteAsync(cleanClaim, CancellationToken.None);
        await _queue.CompleteAsync(rejectsClaim, CancellationToken.None);

        var cleanRow = await ReadJobAsync(clean.Id);
        var rejectsRow = await ReadJobAsync(withRejects.Id);
        Assert.Equal(ImportStatus.Completed, cleanRow.Status);
        Assert.Equal(ImportStatus.PartiallyCompleted, rejectsRow.Status);
        Assert.All([cleanRow, rejectsRow], row =>
        {
            Assert.NotNull(row.CompletedAt);
            Assert.Null(row.LockedBy);
            Assert.Null(row.LeaseExpiresAt);
        });
    }

    private async Task<ClaimedJob> ClaimAsync(string workerId)
    {
        var claimed = await _queue.TryClaimAsync(workerId, CancellationToken.None);
        Assert.NotNull(claimed);
        return claimed;
    }

    /// <summary>
    /// Starts every claim behind one gate and releases them together, so the claims overlap as much as
    /// possible. No delays: the result is decided by the database locks, not by timing.
    /// </summary>
    private async Task<ClaimedJob?[]> ClaimConcurrentlyAsync(int workerCount)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var claims = Enumerable.Range(1, workerCount)
            .Select(i => Task.Run(async () =>
            {
                await gate.Task;
                return await _queue.TryClaimAsync($"worker-{i}", CancellationToken.None);
            }))
            .ToArray();

        gate.SetResult();
        return await Task.WhenAll(claims);
    }

    private async Task<ImportJob> SeedJobAsync(DateTimeOffset uploadedAt)
    {
        _userId ??= await fixture.SeedUserAsync(Roles.Operator);
        _jobCount++;

        var job = ImportJob.Create(
            Guid.CreateVersion7(),
            $"IMP-20261130-{_jobCount:D6}",
            "customers.csv",
            $"{Guid.NewGuid():N}.csv",
            fileSizeBytes: 10,
            contentSha256: new string('a', 64),
            _userId.Value,
            uploadedAt);

        await using var context = fixture.CreateDbContext();
        context.ImportJobs.Add(job);
        await context.SaveChangesAsync();
        return job;
    }

    private async Task<ImportJob> ReadJobAsync(Guid id)
    {
        await using var context = fixture.CreateDbContext();
        return await context.ImportJobs.AsNoTracking().SingleAsync(j => j.Id == id);
    }

    /// <summary>Simulates an expired lease without waiting for it.</summary>
    private async Task ExpireLeaseAsync(Guid id)
    {
        await using var command = fixture.DataSource.CreateCommand(
            "UPDATE import_jobs SET lease_expires_at = now() - interval '1 second' WHERE id = $1");
        command.Parameters.AddWithValue(id);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Stands in for the batch writer: checkpoint and all four counters in one statement (CHECK constraint).</summary>
    private async Task CommitBatchAsync(Guid id, int lastCommittedRow, int success, int failed, int duplicate)
    {
        await using var command = fixture.DataSource.CreateCommand(
            """
            UPDATE import_jobs
            SET last_committed_row = $2,
                processed_rows = $3 + $4 + $5,
                success_rows = $3,
                failed_rows = $4,
                duplicate_rows = $5
            WHERE id = $1
            """);
        command.Parameters.AddWithValue(id);
        command.Parameters.AddWithValue(lastCommittedRow);
        command.Parameters.AddWithValue(success);
        command.Parameters.AddWithValue(failed);
        command.Parameters.AddWithValue(duplicate);
        await command.ExecuteNonQueryAsync();
    }
}
