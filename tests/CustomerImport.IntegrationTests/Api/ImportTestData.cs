using System.Net.Http.Json;
using Npgsql;

namespace CustomerImport.IntegrationTests.Api;

/// <summary>One import job to insert directly into the database; the defaults describe a finished job.</summary>
internal sealed record JobSeed(Guid UploadedBy, string JobNumber, DateTimeOffset UploadedAt)
{
    public string Status { get; init; } = "Completed";
    public int? TotalRows { get; init; }
    public int SuccessRows { get; init; }
    public int FailedRows { get; init; }
    public int DuplicateRows { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
}

/// <summary>
/// Seeds jobs and error rows with plain SQL, so the query tests do not depend on the import pipeline.
/// Error rows come from generate_series in one statement, so even a 200,000-row report is seeded in a moment.
/// </summary>
internal static class ImportTestData
{
    private const string InsertJobSql = """
        INSERT INTO import_jobs (id, job_number, original_file_name, stored_file_name, file_size_bytes, content_sha256,
                                 status, total_rows, processed_rows, success_rows, failed_rows, duplicate_rows,
                                 uploaded_by, uploaded_at, started_at, completed_at)
        VALUES (@id, @jobNumber, 'customers.csv', 'stored.csv', 1000, repeat('a', 64),
                @status, @totalRows, @processed, @success, @failed, @duplicate,
                @uploadedBy, @uploadedAt, @startedAt, @completedAt)
        """;

    private const string InsertErrorsSql = """
        INSERT INTO import_row_errors (job_id, row_number, error_type, error_codes, error_message, raw_data)
        SELECT @jobId, n, @errorType, @codes, 'Satır geçersiz.', COALESCE(@rawData, 'C-' || n || ',Ayşe,Yılmaz')
        FROM generate_series(@firstRow, @firstRow + @count - 1) AS n
        """;

    /// <summary>The id of the user the client's token was minted for, read from the test-only protected route.</summary>
    public static async Task<Guid> GetUserIdAsync(HttpClient client)
    {
        var caller = await client.GetFromJsonAsync<CallerBody>(ApiFactory.ProtectedPath)
            ?? throw new InvalidOperationException("Empty body.");
        return caller.Id;
    }

    public static async Task<Guid> SeedJobAsync(NpgsqlDataSource dataSource, JobSeed job)
    {
        var id = Guid.CreateVersion7();
        var processed = job.SuccessRows + job.FailedRows + job.DuplicateRows;

        await using var command = dataSource.CreateCommand(InsertJobSql);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("jobNumber", job.JobNumber);
        command.Parameters.AddWithValue("status", job.Status);
        command.Parameters.AddWithValue("totalRows", (object?)job.TotalRows ?? DBNull.Value);
        command.Parameters.AddWithValue("processed", processed);
        command.Parameters.AddWithValue("success", job.SuccessRows);
        command.Parameters.AddWithValue("failed", job.FailedRows);
        command.Parameters.AddWithValue("duplicate", job.DuplicateRows);
        command.Parameters.AddWithValue("uploadedBy", job.UploadedBy);
        command.Parameters.AddWithValue("uploadedAt", job.UploadedAt);
        command.Parameters.AddWithValue("startedAt", (object?)job.StartedAt ?? DBNull.Value);
        command.Parameters.AddWithValue("completedAt", (object?)job.CompletedAt ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
        return id;
    }

    /// <summary>Inserts <paramref name="count"/> error rows numbered firstRow, firstRow + 1, ...</summary>
    public static async Task SeedErrorsAsync(
        NpgsqlDataSource dataSource,
        Guid jobId,
        int firstRow,
        int count,
        string errorType = "Validation",
        string[]? codes = null,
        string? rawData = null)
    {
        await using var command = dataSource.CreateCommand(InsertErrorsSql);
        command.Parameters.AddWithValue("jobId", jobId);
        command.Parameters.AddWithValue("errorType", errorType);
        command.Parameters.AddWithValue("codes", codes ?? ["NAME_INVALID"]);
        command.Parameters.AddWithValue("rawData", (object?)rawData ?? DBNull.Value);
        command.Parameters.AddWithValue("firstRow", firstRow);
        command.Parameters.AddWithValue("count", count);
        await command.ExecuteNonQueryAsync();
    }

    private sealed record CallerBody(Guid Id, bool IsAdmin);
}
