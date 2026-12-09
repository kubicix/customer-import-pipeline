using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using CustomerImport.Domain.Users;
using CustomerImport.IntegrationTests.Api;
using CustomerImport.IntegrationTests.Infrastructure;
using CustomerImport.Worker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CustomerImport.IntegrationTests.EndToEnd;

/// <summary>
/// The whole product in one process: the real Api accepts a file, a real worker host (the same composition the
/// Worker's Program uses) imports it, and the Api's read endpoints report the result. Only PostgreSQL is a container.
/// </summary>
[Collection("postgres")]
public sealed class ImportFlowTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string ImportsPath = "/api/v1/imports";
    private const string Header = "Customer ID,First Name,Last Name,National ID,Email,Phone,Birth Date,Created Date";
    private const int ValidCustomers = 470;
    private const int DuplicateRows = 10;
    private const int InvalidRows = 20;

    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Uploaded_file_is_processed_and_reported_end_to_end()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        using var worker = BuildWorker(factory.StoragePath);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await worker.StartAsync(timeout.Token);
        try
        {
            var accepted = await UploadAsync(client, CreateCsv(), timeout.Token);
            var job = await WaitUntilFinishedAsync(client, accepted.Id, timeout.Token);

            Assert.Equal("PartiallyCompleted", job.Status);
            Assert.Equal(500, job.TotalRows);
            Assert.Equal(500, job.ProcessedRows);
            Assert.Equal(ValidCustomers, job.SuccessRows);
            Assert.Equal(InvalidRows, job.FailedRows);
            Assert.Equal(DuplicateRows, job.DuplicateRows);

            await AssertReportsAsync(client, accepted.Id, timeout.Token);
            Assert.Equal(ValidCustomers, await CountCustomersAsync());
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Re_uploading_the_same_file_reports_every_valid_row_as_duplicate()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        using var worker = BuildWorker(factory.StoragePath);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await worker.StartAsync(timeout.Token);
        try
        {
            var csv = CreateCsv();
            var first = await UploadAsync(client, csv, timeout.Token);
            await WaitUntilFinishedAsync(client, first.Id, timeout.Token);

            var second = await UploadAsync(client, csv, timeout.Token);
            var job = await WaitUntilFinishedAsync(client, second.Id, timeout.Token);

            Assert.Equal("PartiallyCompleted", job.Status);
            Assert.Equal(0, job.SuccessRows);
            Assert.Equal(ValidCustomers + DuplicateRows, job.DuplicateRows);
            Assert.Equal(InvalidRows, job.FailedRows);
            Assert.Equal(ValidCustomers, await CountCustomersAsync());
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    // Every rejected row is reachable three ways: the breakdown, the paged list and the CSV export.
    private static async Task AssertReportsAsync(HttpClient client, Guid jobId, CancellationToken ct)
    {
        var summary = await client.GetFromJsonAsync<SummaryBody>($"{ImportsPath}/{jobId}/summary", ct)
            ?? throw new InvalidOperationException("Empty summary.");
        Assert.True(summary.ErrorBreakdown.Sum(entry => entry.Count) >= InvalidRows + DuplicateRows);

        var errors = await client.GetFromJsonAsync<ErrorPageBody>($"{ImportsPath}/{jobId}/errors?limit=500", ct)
            ?? throw new InvalidOperationException("Empty error page.");
        Assert.Equal(InvalidRows + DuplicateRows, errors.Items.Count);
        Assert.Null(errors.NextCursor);

        using var export = await client.GetAsync($"{ImportsPath}/{jobId}/errors/export", ct);
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        var lines = (await export.Content.ReadAsStringAsync(ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(1 + InvalidRows + DuplicateRows, lines.Length);
    }

    // The production composition (AddImportWorker) with test settings, sharing the Api's database and upload folder.
    private IHost BuildWorker(string storagePath)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = fixture.ConnectionString,
            ["Import:StoragePath"] = storagePath,
            ["Import:BatchSize"] = "100",
            ["Import:PollInterval"] = "00:00:00.100",
        });
        builder.Services.AddImportWorker(builder.Configuration);
        return builder.Build();
    }

    // 470 valid customers, then 10 rows that repeat the keys of the first ten (duplicates), then 20 rows with a
    // bad national id. The duplicates sit in a later batch than their originals, so the unique index decides.
    private static byte[] CreateCsv()
    {
        var text = new StringBuilder(Header).Append('\n');
        for (var key = 0; key < ValidCustomers; key++)
        {
            text.Append(CultureInfo.InvariantCulture, $"C-{key:D5},Ayşe,Yılmaz,{SyntheticNationalId.From(key + 1)},user{key}@example.com,05321234567,1990-04-15,2024-01-05\n");
        }

        for (var key = 0; key < DuplicateRows; key++)
        {
            text.Append(CultureInfo.InvariantCulture, $"C-{key:D5},Ayşe,Yılmaz,{SyntheticNationalId.From(key + 1)},again{key}@example.com,05321234567,1990-04-15,2024-01-05\n");
        }

        for (var n = 0; n < InvalidRows; n++)
        {
            text.Append(CultureInfo.InvariantCulture, $"BAD-{n:D5},Ayşe,Yılmaz,123,bad{n}@example.com,05321234567,1990-04-15,2024-01-05\n");
        }

        return Encoding.UTF8.GetBytes(text.ToString());
    }

    private static async Task<JobBody> UploadAsync(HttpClient client, byte[] csv, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent { { new ByteArrayContent(csv), "file", "customers.csv" } };
        using var response = await client.PostAsync(ImportsPath, form, ct);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JobBody>(ct) ?? throw new InvalidOperationException("Empty body.");
    }

    // Polls the Api until the job leaves Pending/Processing; the caller's token bounds the wait.
    private static async Task<JobBody> WaitUntilFinishedAsync(HttpClient client, Guid jobId, CancellationToken ct)
    {
        while (true)
        {
            var job = await client.GetFromJsonAsync<JobBody>($"{ImportsPath}/{jobId}", ct)
                ?? throw new InvalidOperationException("Empty body.");
            if (job.Status is not ("Pending" or "Processing"))
            {
                return job;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
        }
    }

    private async Task<long> CountCustomersAsync()
    {
        await using var command = fixture.DataSource.CreateCommand("SELECT count(*) FROM customers");
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private sealed record JobBody(
        Guid Id, string Status, int? TotalRows, int ProcessedRows, int SuccessRows, int FailedRows, int DuplicateRows);

    private sealed record SummaryBody(List<ErrorCountBody> ErrorBreakdown);

    private sealed record ErrorCountBody(string Code, long Count);

    private sealed record ErrorPageBody(List<object> Items, int? NextCursor);
}
