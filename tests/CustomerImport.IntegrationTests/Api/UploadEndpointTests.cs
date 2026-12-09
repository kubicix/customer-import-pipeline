using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CustomerImport.Domain.Users;
using CustomerImport.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CustomerImport.IntegrationTests.Api;

[Collection("postgres")]
public sealed partial class UploadEndpointTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string ImportsPath = "/api/v1/imports";
    private const string ProblemJson = "application/problem+json";
    private const string Header = "Customer ID,First Name,Last Name,National ID,Email,Phone,Birth Date,Created Date";

    // Only the header is checked at upload time, so the data rows need not be valid customers.
    private static readonly string _validCsv =
        $"{Header}\nC-1,Ayşe,Yılmaz,10000000146,ayse@example.com,05321234567,1990-04-15,2024-01-02\n";

    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Upload_valid_csv_returns_202_with_location_and_pending_job()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);

        using var response = await UploadAsync(client, "customers.csv", _validCsv);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var job = await ReadJobAsync(response);
        Assert.Equal($"/api/v1/imports/{job.Id}", response.Headers.Location?.OriginalString);
        Assert.Matches(JobNumberPattern(), job.JobNumber);
        Assert.Equal("Pending", job.Status);
        Assert.Equal("customers.csv", job.FileName);
        Assert.Equal(Encoding.UTF8.GetByteCount(_validCsv), job.FileSizeBytes);
        Assert.Equal(0, job.ProcessedRows);

        var stored = Assert.Single(Directory.GetFiles(factory.StoragePath));
        Assert.Equal(_validCsv, await File.ReadAllTextAsync(stored));
        Assert.Equal(1, await CountJobsAsync());
    }

    [Fact]
    public async Task Two_uploads_get_distinct_job_numbers()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);

        using var first = await UploadAsync(client, "first.csv", _validCsv);
        using var second = await UploadAsync(client, "second.csv", _validCsv);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.NotEqual((await ReadJobAsync(first)).JobNumber, (await ReadJobAsync(second)).JobNumber);
    }

    [Fact]
    public async Task Same_file_can_be_uploaded_twice()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);

        using var first = await UploadAsync(client, "customers.csv", _validCsv);
        using var second = await UploadAsync(client, "customers.csv", _validCsv);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.NotEqual((await ReadJobAsync(first)).Id, (await ReadJobAsync(second)).Id);
        Assert.Equal(2, Directory.GetFiles(factory.StoragePath).Length);
    }

    [Fact]
    public async Task Non_csv_extension_returns_400_UNSUPPORTED_FILE_TYPE()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);

        using var response = await UploadAsync(client, "customers.txt", _validCsv);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "UNSUPPORTED_FILE_TYPE");
        await AssertNothingStoredAsync(factory);
    }

    [Fact]
    public async Task File_with_wrong_header_returns_400_INVALID_HEADER_and_stores_nothing()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);

        using var response = await UploadAsync(client, "customers.csv", "Name,Surname\nAyşe,Yılmaz\n");

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "INVALID_HEADER");
        await AssertNothingStoredAsync(factory);
    }

    [Fact]
    public async Task File_over_size_limit_returns_413()
    {
        // Its own factory with a 1 KB limit, so a few kilobytes are enough to cross it.
        await using var factory = new ApiFactory(fixture, maxFileSizeBytes: 1024);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var rows = Enumerable.Repeat("C-1,Ayşe,Yılmaz,10000000146,ayse@example.com,05321234567,1990-04-15,2024-01-02", 50);
        var largeCsv = $"{Header}\n{string.Join('\n', rows)}\n";

        using var response = await UploadAsync(client, "customers.csv", largeCsv);

        Assert.True(Encoding.UTF8.GetByteCount(largeCsv) > 4000);
        await AssertProblemAsync(response, HttpStatusCode.RequestEntityTooLarge, "FILE_TOO_LARGE");
        await AssertNothingStoredAsync(factory);
    }

    [Fact]
    public async Task Upload_with_path_traversal_file_name_is_stored_under_generated_name()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);

        // Only the plain filename parameter, as curl and browsers send it: HttpClient would also add filename*,
        // which the reader prefers, and the backslash path would then go untested.
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(_validCsv));
        file.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
        {
            Name = "\"file\"",
            FileName = "\"..\\..\\evil.csv\"",
        };
        form.Add(file);

        using var response = await client.PostAsync(ImportsPath, form);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("evil.csv", (await ReadJobAsync(response)).FileName);
        var stored = Assert.Single(Directory.GetFiles(factory.StoragePath));
        Assert.Matches(StoredFileNamePattern(), Path.GetFileName(stored));
    }

    [Fact]
    public async Task Upload_with_very_long_csv_file_name_is_accepted_and_the_display_name_is_cut_to_255_keeping_the_extension()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);

        using var response = await UploadAsync(client, new string('a', 260) + ".csv", _validCsv);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var fileName = (await ReadJobAsync(response)).FileName;
        Assert.Equal(255, fileName.Length);
        Assert.EndsWith(".csv", fileName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Request_without_file_part_returns_400_FILE_REQUIRED()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        using var form = new MultipartFormDataContent { { new StringContent("not a file"), "note" } };

        using var response = await client.PostAsync(ImportsPath, form);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "FILE_REQUIRED");
        await AssertNothingStoredAsync(factory);
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, string fileName, string csv)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", fileName);
        return await client.PostAsync(ImportsPath, form);
    }

    private static async Task<JobBody> ReadJobAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JobBody>() ?? throw new InvalidOperationException("Empty body.");

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }

    private async Task AssertNothingStoredAsync(ApiFactory factory)
    {
        Assert.Empty(Directory.GetFiles(factory.StoragePath));
        Assert.Equal(0, await CountJobsAsync());
    }

    private async Task<int> CountJobsAsync()
    {
        await using var db = fixture.CreateDbContext();
        return await db.ImportJobs.CountAsync();
    }

    [GeneratedRegex(@"^IMP-\d{8}-\d{6}\z")]
    private static partial Regex JobNumberPattern();

    [GeneratedRegex(@"^[0-9a-f]{32}\.csv\z")]
    private static partial Regex StoredFileNamePattern();

    private sealed record JobBody(Guid Id, string JobNumber, string FileName, long FileSizeBytes, string Status, int ProcessedRows);
}
