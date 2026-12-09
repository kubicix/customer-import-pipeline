using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CustomerImport.Domain.Users;
using CustomerImport.IntegrationTests.Infrastructure;

namespace CustomerImport.IntegrationTests.Api;

[Collection("postgres")]
public sealed class ImportQueryEndpointTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string ImportsPath = "/api/v1/imports";
    private const string ProblemJson = "application/problem+json";

    private static readonly DateTimeOffset _baseTime = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task List_returns_jobs_newest_first_with_paging()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var userId = await ImportTestData.GetUserIdAsync(client);
        foreach (var minutes in new[] { 1, 3, 2 })
        {
            await SeedJobAsync(userId, $"IMP-20261130-00000{minutes}", _baseTime.AddMinutes(minutes));
        }

        var firstPage = await ListAsync(client, "?page=1&pageSize=2");
        var secondPage = await ListAsync(client, "?page=2&pageSize=2");

        Assert.Equal(["IMP-20261130-000003", "IMP-20261130-000002"], firstPage.Items.Select(i => i.JobNumber));
        Assert.Equal(["IMP-20261130-000001"], secondPage.Items.Select(i => i.JobNumber));
        Assert.Equal(3, firstPage.TotalCount);
        Assert.Equal(2, firstPage.PageSize);
        Assert.Equal(2, secondPage.Page);
    }

    [Fact]
    public async Task List_can_be_filtered_by_status_ignoring_case()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var userId = await ImportTestData.GetUserIdAsync(client);
        await SeedJobAsync(userId, "IMP-20261130-000001", _baseTime, status: "Failed");
        await SeedJobAsync(userId, "IMP-20261130-000002", _baseTime.AddMinutes(1), status: "Completed");

        var failed = await ListAsync(client, "?status=failed");

        Assert.Equal(["IMP-20261130-000001"], failed.Items.Select(i => i.JobNumber));
        Assert.Equal(1, failed.TotalCount);
    }

    [Fact]
    public async Task List_treats_empty_status_as_absent()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var userId = await ImportTestData.GetUserIdAsync(client);
        await SeedJobAsync(userId, "IMP-20261130-000001", _baseTime);

        var result = await ListAsync(client, "?status=&page=1&pageSize=20");

        Assert.Equal(1, result.TotalCount);
        Assert.Equal(1, result.Page);
        Assert.Equal(20, result.PageSize);
    }

    [Fact]
    public async Task Operator_sees_only_own_jobs_and_gets_404_for_others_admin_sees_all()
    {
        await using var factory = new ApiFactory(fixture);
        using var operatorA = await factory.CreateClientAsAsync(Roles.Operator);
        using var operatorB = await factory.CreateClientAsAsync(Roles.Operator);
        using var admin = await factory.CreateClientAsAsync(Roles.Admin);
        var jobOfA = await SeedJobAsync(await ImportTestData.GetUserIdAsync(operatorA), "IMP-20261130-000001", _baseTime);
        await SeedJobAsync(await ImportTestData.GetUserIdAsync(operatorB), "IMP-20261130-000002", _baseTime.AddMinutes(1));

        var listForA = await ListAsync(operatorA, string.Empty);
        var listForAdmin = await ListAsync(admin, string.Empty);

        Assert.Equal(["IMP-20261130-000001"], listForA.Items.Select(i => i.JobNumber));
        Assert.Equal(2, listForAdmin.TotalCount);

        using var otherUsersJob = await operatorB.GetAsync($"{ImportsPath}/{jobOfA}");
        using var adminReadsIt = await admin.GetAsync($"{ImportsPath}/{jobOfA}");
        Assert.Equal(HttpStatusCode.NotFound, otherUsersJob.StatusCode);
        Assert.Equal(ProblemJson, otherUsersJob.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.OK, adminReadsIt.StatusCode);
    }

    [Fact]
    public async Task Other_users_job_is_404_on_every_job_endpoint()
    {
        await using var factory = new ApiFactory(fixture);
        using var operatorA = await factory.CreateClientAsAsync(Roles.Operator);
        using var operatorB = await factory.CreateClientAsAsync(Roles.Operator);
        var jobOfA = await SeedJobAsync(await ImportTestData.GetUserIdAsync(operatorA), "IMP-20261130-000001", _baseTime);
        await ImportTestData.SeedErrorsAsync(fixture.DataSource, jobOfA, firstRow: 2, count: 3);
        var unknownJob = Guid.CreateVersion7();

        foreach (var path in new[] { string.Empty, "/summary", "/errors", "/errors/export" })
        {
            using var otherUsers = await operatorB.GetAsync($"{ImportsPath}/{jobOfA}{path}");
            using var unknown = await operatorB.GetAsync($"{ImportsPath}/{unknownJob}{path}");
            AssertProblemResponse(otherUsers, HttpStatusCode.NotFound);
            AssertProblemResponse(unknown, HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task Detail_reports_progress_percent_while_processing()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var userId = await ImportTestData.GetUserIdAsync(client);
        var jobId = await SeedJobAsync(
            userId, "IMP-20261130-000001", _baseTime, status: "Processing", totalRows: 200, successRows: 50);

        using var response = await client.GetAsync($"{ImportsPath}/{jobId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Processing", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(200, json.RootElement.GetProperty("totalRows").GetInt32());
        Assert.Equal(50, json.RootElement.GetProperty("processedRows").GetInt32());
        Assert.Equal(25.0m, json.RootElement.GetProperty("progressPercent").GetDecimal());
    }

    [Fact]
    public async Task Summary_contains_breakdown_by_error_code()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var userId = await ImportTestData.GetUserIdAsync(client);
        var jobId = await SeedJobAsync(
            userId,
            "IMP-20261130-000001",
            _baseTime,
            totalRows: 20,
            successRows: 14,
            failedRows: 5,
            duplicateRows: 1,
            startedAt: _baseTime,
            completedAt: _baseTime.AddSeconds(10));
        await ImportTestData.SeedErrorsAsync(fixture.DataSource, jobId, firstRow: 2, count: 3, codes: ["NAME_INVALID"]);
        await ImportTestData.SeedErrorsAsync(
            fixture.DataSource, jobId, firstRow: 5, count: 2, codes: ["NAME_INVALID", "EMAIL_INVALID"]);
        await ImportTestData.SeedErrorsAsync(
            fixture.DataSource, jobId, firstRow: 7, count: 1, errorType: "Duplicate", codes: ["DUPLICATE_NATIONAL_ID"]);

        using var response = await client.GetAsync($"{ImportsPath}/{jobId}/summary");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var summary = await response.Content.ReadFromJsonAsync<SummaryBody>() ?? throw new InvalidOperationException("Empty body.");
        Assert.Equal(jobId, summary.Job.Id);
        Assert.Equal(10.0, summary.DurationSeconds);
        Assert.Equal(2.0, summary.RowsPerSecond);
        Assert.Equal(70.0m, summary.SuccessRatePercent);
        Assert.Equal(
            [("NAME_INVALID", 5L), ("EMAIL_INVALID", 2L), ("DUPLICATE_NATIONAL_ID", 1L)],
            summary.ErrorBreakdown.Select(b => (b.Code, b.Count)));
    }

    [Fact]
    public async Task Summary_of_a_job_that_has_not_finished_has_no_duration_and_zero_success_rate()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var userId = await ImportTestData.GetUserIdAsync(client);
        var jobId = await SeedJobAsync(userId, "IMP-20261130-000001", _baseTime, status: "Pending");

        using var response = await client.GetAsync($"{ImportsPath}/{jobId}/summary");

        var summary = await response.Content.ReadFromJsonAsync<SummaryBody>() ?? throw new InvalidOperationException("Empty body.");
        Assert.Null(summary.DurationSeconds);
        Assert.Null(summary.RowsPerSecond);
        Assert.Equal(0m, summary.SuccessRatePercent);
        Assert.Empty(summary.ErrorBreakdown);
    }

    [Theory]
    [InlineData("?page=0", "INVALID_PAGE")]
    [InlineData("?page=2147483647", "INVALID_PAGE")]
    [InlineData("?page=214748366&pageSize=20", "INVALID_PAGE")]
    [InlineData("?pageSize=0", "INVALID_PAGE_SIZE")]
    [InlineData("?pageSize=101", "INVALID_PAGE_SIZE")]
    [InlineData("?status=Done", "INVALID_STATUS")]
    [InlineData("?status=1", "INVALID_STATUS")]
    public async Task List_rejects_invalid_query_with_400_and_code(string query, string code)
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);

        using var response = await client.GetAsync($"{ImportsPath}{query}");

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, code);
    }

    private async Task<Guid> SeedJobAsync(
        Guid uploadedBy,
        string jobNumber,
        DateTimeOffset uploadedAt,
        string status = "Completed",
        int? totalRows = null,
        int successRows = 0,
        int failedRows = 0,
        int duplicateRows = 0,
        DateTimeOffset? startedAt = null,
        DateTimeOffset? completedAt = null) =>
        await ImportTestData.SeedJobAsync(fixture.DataSource, new JobSeed(uploadedBy, jobNumber, uploadedAt)
        {
            Status = status,
            TotalRows = totalRows,
            SuccessRows = successRows,
            FailedRows = failedRows,
            DuplicateRows = duplicateRows,
            StartedAt = startedAt,
            CompletedAt = completedAt,
        });

    private static async Task<PageBody> ListAsync(HttpClient client, string query)
    {
        using var response = await client.GetAsync($"{ImportsPath}{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<PageBody>() ?? throw new InvalidOperationException("Empty body.");
    }

    // A 404 is a ProblemDetails body, never an empty response or a CSV, also on the export route.
    private static void AssertProblemResponse(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }

    private sealed record JobBody(Guid Id, string JobNumber, string Status);

    private sealed record PageBody(IReadOnlyList<JobBody> Items, int Page, int PageSize, long TotalCount);

    private sealed record CodeCountBody(string Code, long Count);

    private sealed record SummaryBody(
        JobBody Job,
        double? DurationSeconds,
        double? RowsPerSecond,
        decimal SuccessRatePercent,
        IReadOnlyList<CodeCountBody> ErrorBreakdown);
}
