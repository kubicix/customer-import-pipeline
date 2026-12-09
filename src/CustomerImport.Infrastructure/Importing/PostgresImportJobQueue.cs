using System.Data;
using CustomerImport.Application.Abstractions;
using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CustomerImport.Infrastructure.Importing;

/// <summary>
/// The import_jobs table is the queue: the job record and its queue entry are the same row, so there is no
/// second system to keep in sync. Workers claim with FOR UPDATE SKIP LOCKED, hold a time-limited lease, and
/// every later write is fenced on (locked_by, attempt_count), so a worker that lost its lease cannot write.
/// All lease times use the database clock now(), never the application clock: one clock for every worker.
/// </summary>
public sealed class PostgresImportJobQueue(NpgsqlDataSource dataSource, IOptions<ImportOptions> options) : IImportJobQueue
{
    // Claim step 1: a job whose worker died on its last allowed attempt is closed instead of being retried forever.
    private const string FailExhaustedSql = """
        UPDATE import_jobs
        SET status = 'Failed',
            failure_code = @failureCode,
            failure_reason = @failureReason,
            completed_at = now(),
            locked_by = NULL,
            lease_expires_at = NULL
        WHERE status = 'Processing'
          AND lease_expires_at < now()
          AND attempt_count >= @maxAttempts
        """;

    // Claim step 2: lock the oldest available row, skipping rows another worker has locked, and take it over.
    private const string ClaimNextSql = """
        UPDATE import_jobs j
        SET status = 'Processing',
            locked_by = @workerId,
            lease_expires_at = now() + @lease,
            attempt_count = attempt_count + 1,
            started_at = COALESCE(started_at, now())
        WHERE j.id = (SELECT id
                      FROM import_jobs
                      WHERE status = 'Pending'
                         OR (status = 'Processing' AND lease_expires_at < now())
                      ORDER BY uploaded_at
                      FOR UPDATE SKIP LOCKED
                      LIMIT 1)
        RETURNING id, job_number, stored_file_name, attempt_count, last_committed_row, total_rows
        """;

    // The fencing predicate: the row is changed only while this worker still owns this attempt.
    private const string Fence = "id = @id AND status = 'Processing' AND locked_by = @workerId AND attempt_count = @attempt";

    private const string SetTotalRowsSql = $"""
        UPDATE import_jobs
        SET total_rows = @totalRows
        WHERE {Fence}
        """;

    // FOR UPDATE keeps the batch writer from changing the counters between this read and the final update.
    private const string LockCountersSql = $"""
        SELECT success_rows, failed_rows, duplicate_rows
        FROM import_jobs
        WHERE {Fence}
        FOR UPDATE
        """;

    private const string CompleteSql = $"""
        UPDATE import_jobs
        SET status = @status,
            completed_at = now(),
            locked_by = NULL,
            lease_expires_at = NULL
        WHERE {Fence}
        """;

    private const string FailSql = $"""
        UPDATE import_jobs
        SET status = 'Failed',
            failure_code = @failureCode,
            failure_reason = @failureReason,
            completed_at = now(),
            locked_by = NULL,
            lease_expires_at = NULL
        WHERE {Fence}
        """;

    // A deliberate shutdown is not a failed attempt, so the attempt is given back; checkpoint and counters stay.
    private const string ReleaseSql = $"""
        UPDATE import_jobs
        SET status = 'Pending',
            attempt_count = attempt_count - 1,
            locked_by = NULL,
            lease_expires_at = NULL
        WHERE {Fence}
        """;

    private readonly NpgsqlDataSource _dataSource = dataSource;
    private readonly ImportOptions _options = options.Value;

    public async Task<ClaimedJob?> TryClaimAsync(string workerId, CancellationToken ct)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        // now() is the transaction start time, so both statements judge "expired" at the same instant.
        await using (var failExhausted = new NpgsqlCommand(FailExhaustedSql, connection, transaction))
        {
            failExhausted.Parameters.AddWithValue("failureCode", ImportFailureCodes.MAX_ATTEMPTS_EXCEEDED);
            failExhausted.Parameters.AddWithValue("failureReason", $"İş en fazla {_options.MaxAttempts} denemede tamamlanamadı.");
            failExhausted.Parameters.AddWithValue("maxAttempts", _options.MaxAttempts);
            await failExhausted.ExecuteNonQueryAsync(ct);
        }

        ClaimedJob? claimed;
        await using (var claimNext = new NpgsqlCommand(ClaimNextSql, connection, transaction))
        {
            claimNext.Parameters.AddWithValue("workerId", workerId);
            claimNext.Parameters.AddWithValue("lease", _options.LeaseDuration);
            await using var reader = await claimNext.ExecuteReaderAsync(ct);
            claimed = await reader.ReadAsync(ct) ? ReadClaimedJob(reader, workerId) : null;
        }

        // Committed even when nothing was claimed, so the jobs failed by step 1 stay failed.
        await transaction.CommitAsync(ct);
        return claimed;
    }

    public async Task SetTotalRowsAsync(ClaimedJob job, int totalRows, CancellationToken ct)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = CreateFencedCommand(SetTotalRowsSql, job, connection, transaction: null);
        command.Parameters.AddWithValue("totalRows", totalRows);
        await ExecuteFencedAsync(command, job, ct);
    }

    public async Task CompleteAsync(ClaimedJob job, CancellationToken ct)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        ImportStatus finalStatus;
        await using (var lockCounters = CreateFencedCommand(LockCountersSql, job, connection, transaction))
        await using (var reader = await lockCounters.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct))
            {
                throw new LeaseLostException(job.Id);
            }

            finalStatus = ImportStatusPolicy.ResolveFinal(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
        }

        await using (var complete = CreateFencedCommand(CompleteSql, job, connection, transaction))
        {
            complete.Parameters.AddWithValue("status", finalStatus.ToString());
            await ExecuteFencedAsync(complete, job, ct);
        }

        await transaction.CommitAsync(ct);
    }

    public async Task FailAsync(ClaimedJob job, string failureCode, string reason, CancellationToken ct)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = CreateFencedCommand(FailSql, job, connection, transaction: null);
        command.Parameters.AddWithValue("failureCode", failureCode);
        command.Parameters.AddWithValue("failureReason", reason);
        await ExecuteFencedAsync(command, job, ct);
    }

    public async Task ReleaseAsync(ClaimedJob job, CancellationToken ct)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = CreateFencedCommand(ReleaseSql, job, connection, transaction: null);
        await ExecuteFencedAsync(command, job, ct);
    }

    private static ClaimedJob ReadClaimedJob(NpgsqlDataReader reader, string workerId) => new(
        Id: reader.GetGuid(0),
        JobNumber: reader.GetString(1),
        StoredFileName: reader.GetString(2),
        WorkerId: workerId,
        Attempt: reader.GetInt32(3),
        LastCommittedRow: reader.GetInt32(4),
        TotalRows: reader.IsDBNull(5) ? null : reader.GetInt32(5));

    private static NpgsqlCommand CreateFencedCommand(
        string sql, ClaimedJob job, NpgsqlConnection connection, NpgsqlTransaction? transaction)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", job.Id);
        command.Parameters.AddWithValue("workerId", job.WorkerId);
        command.Parameters.AddWithValue("attempt", job.Attempt);
        return command;
    }

    // Zero rows means the fence did not match: the lease was taken over or the job is already finished.
    private static async Task ExecuteFencedAsync(NpgsqlCommand command, ClaimedJob job, CancellationToken ct)
    {
        if (await command.ExecuteNonQueryAsync(ct) == 0)
        {
            throw new LeaseLostException(job.Id);
        }
    }
}
