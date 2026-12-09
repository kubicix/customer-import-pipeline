using System.Data;
using CustomerImport.Application.Abstractions;
using CustomerImport.Application.Imports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace CustomerImport.Infrastructure.Importing;

/// <summary>
/// Writes one batch in one READ COMMITTED transaction: fence, staging, insert, duplicates, validation errors,
/// counters. The order is fixed. The unique indexes on customers are the only duplicate arbiter, so the result is
/// correct across concurrent files and processes. A deadlock, serialization failure or transient error before the
/// commit retries the whole batch: the batch is in memory and the rollback undid everything, so writing it again is
/// safe. A failure of the commit itself is never retried, because the batch may already be durable; the job then
/// resumes from whichever checkpoint is committed once its lease expires.
/// </summary>
public sealed partial class PostgresImportBatchWriter(
    NpgsqlDataSource dataSource,
    IOptions<ImportOptions> options,
    ILogger<PostgresImportBatchWriter> logger) : IImportBatchWriter
{
    private const int MaxAttempts = 3;
    private static readonly TimeSpan _baseRetryDelay = TimeSpan.FromMilliseconds(100);

    // Step 1: fence and per-job mutex. The row lock is held until commit, so the checkpoint cannot be moved
    // by anyone else in between, and a worker that lost its lease is stopped before it writes anything.
    private const string LockJobSql = """
        SELECT 1
        FROM import_jobs
        WHERE id = @id AND status = 'Processing' AND locked_by = @workerId AND attempt_count = @attempt
        FOR UPDATE
        """;

    // Step 2: staging. Column types equal the customers columns, so step 4 compares like with like and
    // can use the unique indexes; a text column would force a cast on the table side and a sequential scan.
    // ON COMMIT DROP (and any rollback) removes both tables, so every attempt starts clean.
    private const string CreateStagingSql = """
        CREATE TEMP TABLE tmp_batch (
            row_number int,
            customer_no varchar(50),
            national_id char(11),
            first_name varchar(100),
            last_name varchar(100),
            email varchar(254),
            phone varchar(20),
            birth_date date,
            registered_at timestamptz,
            raw_line text) ON COMMIT DROP;
        CREATE TEMP TABLE tmp_inserted (source_row_number int PRIMARY KEY) ON COMMIT DROP;
        """;

    private const string CopyBatchSql = """
        COPY tmp_batch (row_number, customer_no, national_id, first_name, last_name, email, phone, birth_date,
                        registered_at, raw_line)
        FROM STDIN (FORMAT BINARY)
        """;

    // Step 3: the unique indexes decide. No conflict target, so a clash on either key skips the row.
    // ORDER BY row_number makes the lowest row number of the file win a clash inside the batch.
    // A data-modifying CTE is only allowed at the top level, hence INSERT … SELECT FROM ins.
    private const string InsertCustomersSql = """
        WITH ins AS (
            INSERT INTO customers (customer_no, national_id, first_name, last_name, email, phone, birth_date,
                                   registered_at, import_job_id, source_row_number)
            SELECT customer_no, national_id, first_name, last_name, email, phone, birth_date, registered_at,
                   @id, row_number
            FROM tmp_batch
            ORDER BY row_number
            ON CONFLICT DO NOTHING
            RETURNING source_row_number)
        INSERT INTO tmp_inserted
        SELECT source_row_number FROM ins
        """;

    // Step 4: every staged row that was not inserted is a duplicate. A separate statement, so the winning rows
    // (from this batch or another committed file) are visible and the codes say which key matched.
    // No ELSE: a not-inserted row always matches at least one key, and an impossible case fails on NOT NULL.
    private const string InsertDuplicatesSql = """
        INSERT INTO import_row_errors (job_id, row_number, error_type, error_codes, error_message, raw_data)
        SELECT @id, b.row_number, 'Duplicate', d.codes,
               CASE
                   WHEN d.codes = ARRAY['DUPLICATE_CUSTOMER_ID', 'DUPLICATE_NATIONAL_ID']
                       THEN 'Customer ID ve National ID daha önce kaydedilmiş bir müşteriye ait.'
                   WHEN d.codes = ARRAY['DUPLICATE_CUSTOMER_ID']
                       THEN 'Customer ID daha önce kaydedilmiş bir müşteriye ait.'
                   WHEN d.codes = ARRAY['DUPLICATE_NATIONAL_ID']
                       THEN 'National ID daha önce kaydedilmiş bir müşteriye ait.'
               END,
               b.raw_line
        FROM tmp_batch b
        CROSS JOIN LATERAL (SELECT array_remove(ARRAY[
            CASE WHEN EXISTS (SELECT 1 FROM customers c WHERE c.customer_no = b.customer_no) THEN 'DUPLICATE_CUSTOMER_ID' END,
            CASE WHEN EXISTS (SELECT 1 FROM customers c WHERE c.national_id = b.national_id) THEN 'DUPLICATE_NATIONAL_ID' END],
            NULL) AS codes) d
        WHERE NOT EXISTS (SELECT 1 FROM tmp_inserted i WHERE i.source_row_number = b.row_number)
        """;

    // Step 5: validation errors go straight into the error table.
    private const string CopyValidationErrorsSql = """
        COPY import_row_errors (job_id, row_number, error_type, error_codes, error_message, raw_data)
        FROM STDIN (FORMAT BINARY)
        """;

    // Step 6: all four counters in one statement (the CHECK constraint sees them together), plus the checkpoint
    // and the lease extension, in the same transaction as the data. The step 1 row lock makes WHERE id enough.
    private const string UpdateJobSql = """
        UPDATE import_jobs
        SET processed_rows = processed_rows + @processed,
            success_rows = success_rows + @inserted,
            failed_rows = failed_rows + @failed,
            duplicate_rows = duplicate_rows + @duplicates,
            last_committed_row = @lastRow,
            lease_expires_at = now() + @lease
        WHERE id = @id
        """;

    private readonly NpgsqlDataSource _dataSource = dataSource;
    private readonly ImportOptions _options = options.Value;
    private readonly ILogger _logger = logger;

    // One connection and one transaction per attempt: a transient failure can leave the connection unusable.
    public async Task<BatchResult> WriteAsync(ClaimedJob job, ImportBatch batch, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var connection = await _dataSource.OpenConnectionAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

            BatchResult result;
            try
            {
                result = await WriteStepsAsync(connection, transaction, job, batch, ct);
            }
            catch (NpgsqlException ex) when (attempt < MaxAttempts && IsRetryable(ex))
            {
                LogBatchRetry(_logger, job.Id, attempt, (ex as PostgresException)?.SqlState);
                await Task.Delay(RetryDelay(attempt), ct);
                continue;
            }

            // Outside the retry on purpose: a commit error may come after the server committed, and writing the
            // batch again would count it twice.
            await transaction.CommitAsync(ct);
            return result;
        }
    }

    private static bool IsRetryable(NpgsqlException ex) =>
        ex is PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure }
        || ex.IsTransient;

    // 100 ms, 200 ms, … plus up to 50 ms jitter, so two batches that deadlocked do not retry in lockstep.
    private static TimeSpan RetryDelay(int attempt) =>
        (_baseRetryDelay * Math.Pow(2, attempt - 1)) + TimeSpan.FromMilliseconds(Random.Shared.Next(50));

    // Steps 1-6 of one attempt; the caller commits.
    private async Task<BatchResult> WriteStepsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, ClaimedJob job, ImportBatch batch, CancellationToken ct)
    {
        await LockJobAsync(connection, transaction, job, ct);

        var inserted = 0;
        var duplicates = 0;
        if (batch.Valid.Count > 0)
        {
            await StageValidRowsAsync(connection, transaction, batch.Valid, ct);
            inserted = await ExecuteAsync(connection, transaction, InsertCustomersSql, job.Id, ct);
            duplicates = await ExecuteAsync(connection, transaction, InsertDuplicatesSql, job.Id, ct);
        }

        if (batch.Rejected.Count > 0)
        {
            await CopyValidationErrorsAsync(connection, job.Id, batch.Rejected, ct);
        }

        var result = new BatchResult(inserted, duplicates, batch.Rejected.Count);
        await UpdateJobAsync(connection, transaction, job.Id, batch, result, ct);
        return result;
    }

    private static async Task LockJobAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, ClaimedJob job, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(LockJobSql, connection, transaction);
        command.Parameters.AddWithValue("id", job.Id);
        command.Parameters.AddWithValue("workerId", job.WorkerId);
        command.Parameters.AddWithValue("attempt", job.Attempt);

        if (await command.ExecuteScalarAsync(ct) is null)
        {
            throw new LeaseLostException(job.Id);
        }
    }

    private static async Task StageValidRowsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyList<ValidCustomer> rows, CancellationToken ct)
    {
        await using (var create = new NpgsqlCommand(CreateStagingSql, connection, transaction))
        {
            await create.ExecuteNonQueryAsync(ct);
        }

        await using var importer = await connection.BeginBinaryImportAsync(CopyBatchSql, ct);
        foreach (var row in rows)
        {
            await importer.StartRowAsync(ct);
            await importer.WriteAsync(row.RowNumber, NpgsqlDbType.Integer, ct);
            await importer.WriteAsync(row.CustomerNo, NpgsqlDbType.Varchar, ct);
            await importer.WriteAsync(row.NationalId, NpgsqlDbType.Char, ct);
            await importer.WriteAsync(row.FirstName, NpgsqlDbType.Varchar, ct);
            await importer.WriteAsync(row.LastName, NpgsqlDbType.Varchar, ct);
            await importer.WriteAsync(row.Email, NpgsqlDbType.Varchar, ct);
            await importer.WriteAsync(row.Phone, NpgsqlDbType.Varchar, ct);
            await importer.WriteAsync(row.BirthDate, NpgsqlDbType.Date, ct);
            // timestamptz accepts only offset 0 from Npgsql; the instant is unchanged.
            await importer.WriteAsync(row.RegisteredAt.ToUniversalTime(), NpgsqlDbType.TimestampTz, ct);
            await importer.WriteAsync(row.RawLine, NpgsqlDbType.Text, ct);
        }

        await importer.CompleteAsync(ct);
    }

    private static async Task CopyValidationErrorsAsync(
        NpgsqlConnection connection, Guid jobId, IReadOnlyList<RejectedRow> rows, CancellationToken ct)
    {
        await using var importer = await connection.BeginBinaryImportAsync(CopyValidationErrorsSql, ct);
        foreach (var row in rows)
        {
            await importer.StartRowAsync(ct);
            await importer.WriteAsync(jobId, NpgsqlDbType.Uuid, ct);
            await importer.WriteAsync(row.RowNumber, NpgsqlDbType.Integer, ct);
            await importer.WriteAsync(row.Type.ToString(), NpgsqlDbType.Varchar, ct);
            await importer.WriteAsync(row.Errors.Select(e => e.Code).ToArray(), NpgsqlDbType.Array | NpgsqlDbType.Text, ct);
            await importer.WriteAsync(string.Join(" | ", row.Errors.Select(e => e.Message)), NpgsqlDbType.Text, ct);
            await importer.WriteAsync(row.RawLine, NpgsqlDbType.Text, ct);
        }

        await importer.CompleteAsync(ct);
    }

    private async Task UpdateJobAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid jobId, ImportBatch batch, BatchResult result,
        CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(UpdateJobSql, connection, transaction);
        command.Parameters.AddWithValue("id", jobId);
        command.Parameters.AddWithValue("processed", batch.Valid.Count + batch.Rejected.Count);
        command.Parameters.AddWithValue("inserted", result.Inserted);
        command.Parameters.AddWithValue("failed", result.Failed);
        command.Parameters.AddWithValue("duplicates", result.Duplicates);
        command.Parameters.AddWithValue("lastRow", batch.LastRowNumber);
        command.Parameters.AddWithValue("lease", _options.LeaseDuration);
        await command.ExecuteNonQueryAsync(ct);
    }

    // Returns the rows affected, which is the inserted count for step 3 and the duplicate count for step 4.
    private static async Task<int> ExecuteAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, Guid jobId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", jobId);
        return await command.ExecuteNonQueryAsync(ct);
    }

    // Only the job id, attempt and SqlState are logged, never row contents (personal data).
    [LoggerMessage(Level = LogLevel.Warning, Message = "Batch write for import job {JobId} failed on attempt {Attempt} with SqlState {SqlState}; retrying.")]
    private static partial void LogBatchRetry(ILogger logger, Guid jobId, int attempt, string? sqlState);
}
