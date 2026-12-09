using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CustomerImport.Domain.Users;
using CustomerImport.IntegrationTests.Infrastructure;

namespace CustomerImport.IntegrationTests.Api;

[Collection("postgres")]
public sealed class ErrorReportEndpointTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string ImportsPath = "/api/v1/imports";
    private const string ProblemJson = "application/problem+json";
    private const string JobNumber = "IMP-20261130-000001";
    private const string Header = "Row Number,Error Type,Error Codes,Error Message,Raw Data";
    private const int LargeReportRows = 200_000;

    private static readonly byte[] _utf8Bom = [0xEF, 0xBB, 0xBF];

    private static readonly DateTimeOffset _uploadedAt = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Errors_are_paged_by_cursor_without_gaps_or_repeats()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var jobId = await SeedJobAsync(client);
        await ImportTestData.SeedErrorsAsync(fixture.DataSource, jobId, firstRow: 2, count: 120);

        var first = await GetErrorsAsync(client, jobId, "?limit=50");
        var second = await GetErrorsAsync(client, jobId, $"?limit=50&cursor={first.NextCursor}");
        var third = await GetErrorsAsync(client, jobId, $"?limit=50&cursor={second.NextCursor}");

        Assert.Equal([50, 50, 20], [first.Items.Count, second.Items.Count, third.Items.Count]);
        Assert.Equal(51, first.NextCursor);
        Assert.Equal(101, second.NextCursor);
        Assert.Null(third.NextCursor);
        var allRows = first.Items.Concat(second.Items).Concat(third.Items).Select(e => e.RowNumber).ToList();
        Assert.Equal(Enumerable.Range(2, 120), allRows);
    }

    [Fact]
    public async Task Errors_page_that_ends_exactly_at_the_limit_has_no_next_cursor()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var jobId = await SeedJobAsync(client);
        await ImportTestData.SeedErrorsAsync(fixture.DataSource, jobId, firstRow: 2, count: 50);

        var page = await GetErrorsAsync(client, jobId, "?limit=50");

        Assert.Equal(50, page.Items.Count);
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task Errors_can_be_filtered_by_type()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var jobId = await SeedJobAsync(client);
        await ImportTestData.SeedErrorsAsync(fixture.DataSource, jobId, firstRow: 2, count: 3);
        await ImportTestData.SeedErrorsAsync(
            fixture.DataSource, jobId, firstRow: 5, count: 2, errorType: "Duplicate", codes: ["DUPLICATE_CUSTOMER_ID"]);

        var duplicates = await GetErrorsAsync(client, jobId, "?type=Duplicate");
        var validation = await GetErrorsAsync(client, jobId, "?type=validation");

        Assert.Equal([5, 6], duplicates.Items.Select(e => e.RowNumber));
        Assert.All(duplicates.Items, e => Assert.Equal("Duplicate", e.ErrorType));
        Assert.Equal(["DUPLICATE_CUSTOMER_ID"], duplicates.Items[0].ErrorCodes);
        Assert.Equal([2, 3, 4], validation.Items.Select(e => e.RowNumber));
    }

    [Fact]
    public async Task Errors_treat_empty_type_as_absent()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var jobId = await SeedJobAsync(client);
        await ImportTestData.SeedErrorsAsync(fixture.DataSource, jobId, firstRow: 2, count: 3);

        var page = await GetErrorsAsync(client, jobId, "?type=&cursor=0&limit=50");

        Assert.Equal([2, 3, 4], page.Items.Select(e => e.RowNumber));
    }

    [Theory]
    [InlineData("?limit=0", "INVALID_LIMIT")]
    [InlineData("?limit=501", "INVALID_LIMIT")]
    [InlineData("?type=Other", "INVALID_ERROR_TYPE")]
    [InlineData("?cursor=-1", "INVALID_CURSOR")]
    public async Task Errors_reject_invalid_query_with_400_and_code(string query, string code)
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var jobId = await SeedJobAsync(client);

        using var response = await client.GetAsync($"{ImportsPath}/{jobId}/errors{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Export_returns_csv_with_header_bom_and_one_line_per_error()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var jobId = await SeedJobAsync(client);
        await ImportTestData.SeedErrorsAsync(
            fixture.DataSource, jobId, firstRow: 2, count: 2, codes: ["NAME_INVALID", "EMAIL_INVALID"]);
        await ImportTestData.SeedErrorsAsync(
            fixture.DataSource,
            jobId,
            firstRow: 4,
            count: 1,
            errorType: "Duplicate",
            codes: ["DUPLICATE_NATIONAL_ID"],
            rawData: "C-4,\"Ayşe, Hanım\",Yılmaz");

        using var response = await client.GetAsync($"{ImportsPath}/{jobId}/errors/export");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal($"{JobNumber}-errors.csv", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));

        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(_utf8Bom, bytes[..3]);
        var lines = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n");
        Assert.Equal(
            [
                Header,
                "2,Validation,NAME_INVALID;EMAIL_INVALID,Satır geçersiz.,\"C-2,Ayşe,Yılmaz\"",
                "3,Validation,NAME_INVALID;EMAIL_INVALID,Satır geçersiz.,\"C-3,Ayşe,Yılmaz\"",
                "4,Duplicate,DUPLICATE_NATIONAL_ID,Satır geçersiz.,\"C-4,\"\"Ayşe, Hanım\"\",Yılmaz\"",
                string.Empty,
            ],
            lines);
    }

    [Fact]
    public async Task Export_of_a_job_without_errors_is_just_the_header()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var jobId = await SeedJobAsync(client);

        using var response = await client.GetAsync($"{ImportsPath}/{jobId}/errors/export");

        // Read as bytes: ReadAsStringAsync drops the BOM, and the BOM is what this test is about.
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(_utf8Bom.Concat(Encoding.UTF8.GetBytes(Header + "\r\n")), bytes);
    }

    [Fact]
    public async Task Export_neutralizes_formula_cells()
    {
        const string formula = "=cmd|' /C calc'!A0";
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var jobId = await SeedJobAsync(client);
        await ImportTestData.SeedErrorsAsync(fixture.DataSource, jobId, firstRow: 2, count: 1, rawData: formula);

        using var response = await client.GetAsync($"{ImportsPath}/{jobId}/errors/export");

        var lines = (await response.Content.ReadAsStringAsync()).Split("\r\n");
        Assert.EndsWith(",'" + formula, lines[1], StringComparison.Ordinal);
        Assert.DoesNotContain(",=", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_with_semicolon_delimiter_separates_and_quotes_by_semicolon()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var jobId = await SeedJobAsync(client);
        await ImportTestData.SeedErrorsAsync(
            fixture.DataSource, jobId, firstRow: 2, count: 1, codes: ["NAME_INVALID", "EMAIL_INVALID"], rawData: "C-2;Ayşe;Yılmaz");
        await ImportTestData.SeedErrorsAsync(
            fixture.DataSource, jobId, firstRow: 3, count: 1, codes: ["NAME_INVALID"], rawData: "C-3,\"Ayşe\",Yılmaz");

        using var response = await client.GetAsync($"{ImportsPath}/{jobId}/errors/export?delimiter=semicolon");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var lines = (await response.Content.ReadAsStringAsync()).Split("\r\n");
        Assert.Equal(
            [
                "Row Number;Error Type;Error Codes;Error Message;Raw Data",
                "2;Validation;\"NAME_INVALID;EMAIL_INVALID\";Satır geçersiz.;\"C-2;Ayşe;Yılmaz\"",
                "3;Validation;NAME_INVALID;Satır geçersiz.;\"C-3,\"\"Ayşe\"\",Yılmaz\"",
                string.Empty,
            ],
            lines);
    }

    // Whichever separator the spreadsheet splits on, no piece of the line may start with a formula trigger.
    [Theory]
    [InlineData("")]
    [InlineData("?delimiter=")]
    [InlineData("?delimiter=comma")]
    [InlineData("?delimiter=Semicolon")]
    public async Task Export_neutralizes_formulas_inside_raw_data_under_either_separator(string query)
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var jobId = await SeedJobAsync(client);
        await ImportTestData.SeedErrorsAsync(fixture.DataSource, jobId, firstRow: 2, count: 1, rawData: "C-2;=1+1;\"@x\",-3");

        using var response = await client.GetAsync($"{ImportsPath}/{jobId}/errors/export{query}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = (await response.Content.ReadAsStringAsync()).Split("\r\n")[1];
        Assert.Contains("'=1+1", row, StringComparison.Ordinal);
        foreach (var piece in row.Split([',', ';']))
        {
            var text = piece.TrimStart('"');
            Assert.False(text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r', $"Piece starts with a formula trigger: {piece}");
        }
    }

    [Theory]
    [InlineData("?delimiter=tab")]
    [InlineData("?delimiter=;")]
    public async Task Export_rejects_invalid_delimiter_with_400_and_code(string query)
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var jobId = await SeedJobAsync(client);

        using var response = await client.GetAsync($"{ImportsPath}/{jobId}/errors/export{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("INVALID_DELIMITER", json.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Export_streams_without_buffering_large_reports()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var jobId = await SeedJobAsync(client);
        await ImportTestData.SeedErrorsAsync(fixture.DataSource, jobId, firstRow: 2, count: LargeReportRows);

        // ResponseHeadersRead: the call returns when the headers arrive, and the body is read as it is written.
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{ImportsPath}/{jobId}/errors/export");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentLength);

        await using var body = await response.Content.ReadAsStreamAsync();
        var bom = new byte[_utf8Bom.Length];
        await body.ReadExactlyAsync(bom);
        using var reader = new StreamReader(body, Encoding.UTF8);
        var firstLine = await reader.ReadLineAsync();
        var lineCount = 1;
        while (await reader.ReadLineAsync() is not null)
        {
            lineCount++;
        }

        Assert.Equal(_utf8Bom, bom);
        Assert.Equal(Header, firstLine);
        Assert.Equal(LargeReportRows + 1, lineCount);
    }

    private async Task<Guid> SeedJobAsync(HttpClient client) =>
        await ImportTestData.SeedJobAsync(
            fixture.DataSource, new JobSeed(await ImportTestData.GetUserIdAsync(client), JobNumber, _uploadedAt));

    private static async Task<ErrorPageBody> GetErrorsAsync(HttpClient client, Guid jobId, string query)
    {
        using var response = await client.GetAsync($"{ImportsPath}/{jobId}/errors{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<ErrorPageBody>() ?? throw new InvalidOperationException("Empty body.");
    }

    private sealed record ErrorBody(int RowNumber, string ErrorType, IReadOnlyList<string> ErrorCodes, string ErrorMessage, string RawData);

    private sealed record ErrorPageBody(IReadOnlyList<ErrorBody> Items, int? NextCursor);
}
