using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CustomerImport.Application.Abstractions;
using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;
using CustomerImport.Domain.Users;
using CustomerImport.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CustomerImport.IntegrationTests.Api;

/// <summary>Every error answer is application/problem+json with a machine code (400/413) and a traceId.</summary>
[Collection("postgres")]
public sealed class ErrorContractTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string ImportsPath = "/api/v1/imports";
    private const string ProblemJson = "application/problem+json";
    private const string InternalDetail = "secret internal detail";

    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Unhandled_exception_returns_500_problem_details_without_internal_details()
    {
        var logs = new CapturingLoggerProvider();
        await using var factory = new ApiFactory(fixture);
        using var tokenClient = await factory.CreateClientAsAsync(Roles.Operator);

        // The real route, with its repository swapped for one that fails: no test-only route in the Api.
        await using var failingFactory = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddScoped<IImportJobRepository, ThrowingJobRepository>();
            services.AddSingleton<ILoggerProvider>(logs);
        }));
        using var client = failingFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = tokenClient.DefaultRequestHeaders.Authorization;

        using var response = await client.GetAsync(ImportsPath);

        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain("Exception", body, StringComparison.Ordinal);
        Assert.DoesNotContain("at ", body, StringComparison.Ordinal);
        Assert.DoesNotContain(InternalDetail, body, StringComparison.Ordinal);

        using var json = JsonDocument.Parse(body);
        Assert.Equal("Beklenmeyen bir hata oluştu.", json.RootElement.GetProperty("detail").GetString());
        Assert.Equal("INTERNAL_ERROR", json.RootElement.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(json.RootElement.GetProperty("traceId").GetString()));

        // The cause is in the log, with the full exception, and only there.
        var logged = Assert.Single(logs.Entries, entry => entry.Exception is InvalidOperationException);
        Assert.Equal(LogLevel.Error, logged.Level);
        Assert.Equal(InternalDetail, logged.Exception!.Message);
    }

    [Fact]
    public async Task Validation_failure_returns_problem_details_with_machine_code()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);

        using var response = await client.GetAsync($"{ImportsPath}?pageSize=0");

        var problem = await ReadProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal("INVALID_PAGE_SIZE", problem.GetProperty("code").GetString());
        Assert.Equal(ImportsPath, problem.GetProperty("instance").GetString());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("traceId").GetString()));
    }

    [Theory]
    [InlineData("?page=abc", "INVALID_PAGE")]
    [InlineData("?pageSize=ten", "INVALID_PAGE_SIZE")]
    [InlineData("?page=99999999999", "INVALID_PAGE")]
    public async Task Non_numeric_list_parameter_returns_400_with_machine_code(string query, string code)
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);

        using var response = await client.GetAsync($"{ImportsPath}{query}");

        var problem = await ReadProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal(code, problem.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("?cursor=abc", "INVALID_CURSOR")]
    [InlineData("?limit=lots", "INVALID_LIMIT")]
    public async Task Non_numeric_error_parameter_returns_400_with_machine_code(string query, string code)
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var jobId = await ImportTestData.SeedJobAsync(
            fixture.DataSource, new JobSeed(await ImportTestData.GetUserIdAsync(client), "IMP-20261130-000001", DateTimeOffset.UtcNow));

        using var response = await client.GetAsync($"{ImportsPath}/{jobId}/errors{query}");

        var problem = await ReadProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal(code, problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Empty_numeric_parameters_mean_the_default()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        var jobId = await ImportTestData.SeedJobAsync(
            fixture.DataSource, new JobSeed(await ImportTestData.GetUserIdAsync(client), "IMP-20261130-000001", DateTimeOffset.UtcNow));

        using var list = await client.GetAsync($"{ImportsPath}?page=&pageSize=");
        using var errors = await client.GetAsync($"{ImportsPath}/{jobId}/errors?cursor=&limit=");

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(HttpStatusCode.OK, errors.StatusCode);
    }

    [Fact]
    public async Task Unknown_route_returns_404_problem_details()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);

        using var response = await client.GetAsync("/api/v1/no-such-route");

        var problem = await ReadProblemAsync(response, HttpStatusCode.NotFound);
        Assert.Equal(404, problem.GetProperty("status").GetInt32());
        Assert.Equal("NOT_FOUND", problem.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task Handler_results_and_authentication_failures_also_carry_trace_id_and_instance()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        using var anonymous = factory.CreateClient();
        var missingJob = $"{ImportsPath}/{Guid.NewGuid()}";

        using var notFound = await client.GetAsync(missingJob);
        using var unauthorized = await anonymous.GetAsync(ImportsPath);

        var notFoundProblem = await ReadProblemAsync(notFound, HttpStatusCode.NotFound);
        Assert.Equal(missingJob, notFoundProblem.GetProperty("instance").GetString());
        Assert.Equal("JOB_NOT_FOUND", notFoundProblem.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(notFoundProblem.GetProperty("traceId").GetString()));

        var unauthorizedProblem = await ReadProblemAsync(unauthorized, HttpStatusCode.Unauthorized);
        Assert.Equal(ImportsPath, unauthorizedProblem.GetProperty("instance").GetString());
        Assert.Equal("UNAUTHORIZED", unauthorizedProblem.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(unauthorizedProblem.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task Upload_over_the_rate_limit_returns_429_with_machine_code()
    {
        await using var factory = new ApiFactory(fixture);
        using var tokenClient = await factory.CreateClientAsAsync(Roles.Operator);
        await using var limited = factory.WithWebHostBuilder(builder => builder.UseSetting("RateLimit:UploadPerMinute", "1"));
        using var client = limited.CreateClient();
        client.DefaultRequestHeaders.Authorization = tokenClient.DefaultRequestHeaders.Authorization;

        using var first = await PostRawMultipartAsync(client, "not a real upload");
        using var second = await PostRawMultipartAsync(client, "not a real upload");

        Assert.NotEqual(HttpStatusCode.TooManyRequests, first.StatusCode);
        var problem = await ReadProblemAsync(second, HttpStatusCode.TooManyRequests);
        Assert.Equal("TOO_MANY_REQUESTS", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Login_over_the_rate_limit_returns_429_with_machine_code()
    {
        await using var limited = new ApiFactory(fixture, loginPerMinute: 1);
        using var client = limited.CreateClient();
        using var attempt = new StringContent("{\"userName\":\"nobody\",\"password\":\"wrong\"}", Encoding.UTF8, "application/json");

        using var first = await client.PostAsync("/api/v1/auth/login", attempt);
        using var second = await client.PostAsync("/api/v1/auth/login", attempt);

        var problem = await ReadProblemAsync(second, HttpStatusCode.TooManyRequests);
        Assert.Equal("TOO_MANY_REQUESTS", problem.GetProperty("code").GetString());
        Assert.NotEqual(HttpStatusCode.TooManyRequests, first.StatusCode);
    }

    [Fact]
    public async Task Malformed_multipart_body_returns_400_INVALID_MULTIPART()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);

        using var response = await PostRawMultipartAsync(client, "this is not a multipart body at all");

        var problem = await ReadProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal("INVALID_MULTIPART", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Truncated_multipart_body_returns_400_INVALID_MULTIPART()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        const string Header = "Customer ID,First Name,Last Name,National ID,Email,Phone,Birth Date,Created Date";

        // The file part starts and has content, but the closing boundary never arrives.
        var truncated = "--test-boundary\r\n"
            + "Content-Disposition: form-data; name=\"file\"; filename=\"customers.csv\"\r\n\r\n"
            + $"{Header}\n";
        using var response = await PostRawMultipartAsync(client, truncated);

        var problem = await ReadProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal("INVALID_MULTIPART", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Client_that_disconnects_mid_request_causes_no_error_log()
    {
        var logs = new CapturingLoggerProvider();
        var repository = new BlockingJobRepository();
        await using var factory = new ApiFactory(fixture);
        using var tokenClient = await factory.CreateClientAsAsync(Roles.Operator);
        await using var abortFactory = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddScoped<IImportJobRepository>(_ => repository);
            services.AddSingleton<ILoggerProvider>(logs);
        }));
        using var client = abortFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = tokenClient.DefaultRequestHeaders.Authorization;
        using var clientAbort = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var pending = client.GetAsync(ImportsPath, clientAbort.Token);
        await repository.Started.WaitAsync(timeout.Token);
        await clientAbort.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        // The server finishes the request on its own; the request log line is written last.
        while (!logs.Entries.Any(entry => entry.Message.StartsWith("HTTP GET /api/v1/imports", StringComparison.Ordinal)))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
        }

        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task Upload_that_is_not_multipart_returns_415_problem_details()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Operator);
        using var content = new StringContent("plain text", Encoding.UTF8, "text/plain");

        using var response = await client.PostAsync(ImportsPath, content);

        var problem = await ReadProblemAsync(response, HttpStatusCode.UnsupportedMediaType);
        Assert.Equal("Desteklenmeyen içerik türü.", problem.GetProperty("title").GetString());
        Assert.Equal("UNSUPPORTED_MEDIA_TYPE", problem.GetProperty("code").GetString());
    }

    private static async Task<HttpResponseMessage> PostRawMultipartAsync(HttpClient client, string body)
    {
        using var content = new StringContent(body, Encoding.UTF8);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=test-boundary");
        return await client.PostAsync(ImportsPath, content);
    }

    private static async Task<JsonElement> ReadProblemAsync(HttpResponseMessage response, HttpStatusCode expectedStatus)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    /// <summary>Signals that a request reached it, then waits until the caller gives up (the request is aborted).</summary>
    private sealed class BlockingJobRepository : IImportJobRepository
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public async Task<PagedResult<ImportJob>> ListAsync(ImportListFilter filter, CancellationToken ct)
        {
            _started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("Unreachable: the delay only ends by cancellation.");
        }

        public Task<string> NextJobNumberAsync(DateTimeOffset now, CancellationToken ct) => throw new NotSupportedException();

        public Task AddAsync(ImportJob job, CancellationToken ct) => throw new NotSupportedException();

        public Task<ImportJob?> FindAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>A repository whose every call fails, to prove the failure never reaches the response.</summary>
    private sealed class ThrowingJobRepository : IImportJobRepository
    {
        public Task<string> NextJobNumberAsync(DateTimeOffset now, CancellationToken ct) => throw Failure();

        public Task AddAsync(ImportJob job, CancellationToken ct) => throw Failure();

        public Task<ImportJob?> FindAsync(Guid id, CancellationToken ct) => throw Failure();

        public Task<PagedResult<ImportJob>> ListAsync(ImportListFilter filter, CancellationToken ct) => throw Failure();

        private static InvalidOperationException Failure() => new(InternalDetail);
    }
}
