using System.Net;
using System.Text.Json;
using CustomerImport.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CustomerImport.IntegrationTests.Api;

/// <summary>OpenAPI document, health checks, response headers and the one-line request log.</summary>
[Collection("postgres")]
public sealed class OperationalEndpointTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly string[] _httpMethods = ["get", "post", "put", "patch", "delete"];

    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task OpenApi_document_lists_all_import_endpoints_and_bearer_scheme()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var operations = document.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject()
                .Where(item => _httpMethods.Contains(item.Name))
                .Select(item => $"{item.Name.ToUpperInvariant()} {path.Name}"))
            .Order(StringComparer.Ordinal)
            .ToList();

        // Six import endpoints plus login.
        Assert.Equal(
            [
                "GET /api/v1/imports",
                "GET /api/v1/imports/{id}",
                "GET /api/v1/imports/{id}/errors",
                "GET /api/v1/imports/{id}/errors/export",
                "GET /api/v1/imports/{id}/summary",
                "POST /api/v1/auth/login",
                "POST /api/v1/imports",
            ],
            operations);

        var bearer = document.RootElement.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");
        Assert.Equal("http", bearer.GetProperty("type").GetString());
        Assert.Equal("bearer", bearer.GetProperty("scheme").GetString());
        Assert.Equal("JWT", bearer.GetProperty("bearerFormat").GetString());

        AssertUploadBodyIsDocumented(document.RootElement);
        AssertNumericParametersAreIntegers(document.RootElement);
        AssertExportDelimiterIsDocumented(document.RootElement);
    }

    [Fact]
    public async Task Docs_are_hidden_when_ExposeDocs_is_false()
    {
        await using var factory = new ApiFactory(fixture);
        using var tokenClient = await factory.CreateClientAsAsync(Domain.Users.Roles.Admin);
        await using var hiddenFactory = factory.WithWebHostBuilder(builder => builder.UseSetting("Api:ExposeDocs", "false"));
        using var client = hiddenFactory.CreateClient();

        // Signed in, so the answer is a plain 404; without a token the fallback policy answers 401 for any unknown path.
        client.DefaultRequestHeaders.Authorization = tokenClient.DefaultRequestHeaders.Authorization;

        using var openApi = await client.GetAsync("/openapi/v1.json");
        using var scalar = await client.GetAsync("/scalar");

        Assert.Equal(HttpStatusCode.NotFound, openApi.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, scalar.StatusCode);
    }

    [Fact]
    public async Task Scalar_page_is_served_anonymously_when_docs_are_exposed()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/scalar/v1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Health_ready_is_healthy_with_database_up_and_anonymous()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Health_live_is_healthy_and_anonymous()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Health_ready_is_unhealthy_when_the_storage_folder_is_missing()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = factory.CreateClient();

        // The folder exists once the host has started; removing it simulates a volume that went away.
        Directory.Delete(factory.StoragePath, recursive: true);
        using var response = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Unhealthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Responses_carry_the_nosniff_header_even_for_errors()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = factory.CreateClient();

        using var ok = await client.GetAsync("/health/live");
        using var unauthorized = await client.GetAsync("/api/v1/imports");

        Assert.Equal("nosniff", Assert.Single(ok.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("nosniff", Assert.Single(unauthorized.Headers.GetValues("X-Content-Type-Options")));
    }

    [Fact]
    public async Task Cors_allows_only_the_configured_origin()
    {
        await using var factory = new ApiFactory(fixture);
        await using var corsFactory = factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Cors:AllowedOrigins:0", "https://ui.example.test"));
        using var client = corsFactory.CreateClient();

        using var allowed = await SendWithOriginAsync(client, "https://ui.example.test");
        using var other = await SendWithOriginAsync(client, "https://evil.example.test");

        Assert.Equal("https://ui.example.test", Assert.Single(allowed.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.False(other.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Request_summary_log_has_method_path_and_status_but_no_query_or_token()
    {
        var logs = new CapturingLoggerProvider();
        await using var factory = new ApiFactory(fixture);
        using var tokenClient = await factory.CreateClientAsAsync(Domain.Users.Roles.Operator);
        await using var loggedFactory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<ILoggerProvider>(logs)));
        using var client = loggedFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = tokenClient.DefaultRequestHeaders.Authorization;

        using var response = await client.GetAsync("/api/v1/imports?status=Pending&page=1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var line = Assert.Single(logs.Entries, entry => entry.Message.Contains("/api/v1/imports", StringComparison.Ordinal)).Message;
        Assert.Contains("GET", line, StringComparison.Ordinal);
        Assert.Contains("200", line, StringComparison.Ordinal);
        Assert.DoesNotContain("status=Pending", line, StringComparison.Ordinal);
        Assert.DoesNotContain(tokenClient.DefaultRequestHeaders.Authorization!.Parameter!, line, StringComparison.Ordinal);
    }

    // Scalar builds its "Try it" upload form from this: a required binary field named "file".
    private static void AssertUploadBodyIsDocumented(JsonElement document)
    {
        var upload = document.GetProperty("paths").GetProperty("/api/v1/imports").GetProperty("post");
        var schema = upload.GetProperty("requestBody").GetProperty("content").GetProperty("multipart/form-data").GetProperty("schema");

        var file = schema.GetProperty("properties").GetProperty("file");
        Assert.Equal("string", file.GetProperty("type").GetString());
        Assert.Equal("binary", file.GetProperty("format").GetString());
        Assert.Contains("file", schema.GetProperty("required").EnumerateArray().Select(item => item.GetString()));
    }

    private static void AssertNumericParametersAreIntegers(JsonElement document)
    {
        var paths = document.GetProperty("paths");
        var numeric = new Dictionary<string, string[]>
        {
            ["/api/v1/imports"] = ["page", "pageSize"],
            ["/api/v1/imports/{id}/errors"] = ["cursor", "limit"],
        };

        foreach (var (path, names) in numeric)
        {
            var parameters = paths.GetProperty(path).GetProperty("get").GetProperty("parameters").EnumerateArray().ToList();
            foreach (var name in names)
            {
                var parameter = parameters.Single(item => item.GetProperty("name").GetString() == name);
                Assert.Equal("integer", parameter.GetProperty("schema").GetProperty("type").GetString());
            }
        }
    }

    private static void AssertExportDelimiterIsDocumented(JsonElement document)
    {
        var export = document.GetProperty("paths").GetProperty("/api/v1/imports/{id}/errors/export").GetProperty("get");
        var delimiter = export.GetProperty("parameters").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == "delimiter");

        Assert.Equal("query", delimiter.GetProperty("in").GetString());
        Assert.Equal(
            ["comma", "semicolon"],
            delimiter.GetProperty("schema").GetProperty("enum").EnumerateArray().Select(item => item.GetString()));
        Assert.True(export.GetProperty("responses").TryGetProperty("400", out _));
    }

    private static Task<HttpResponseMessage> SendWithOriginAsync(HttpClient client, string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Add("Origin", origin);
        return client.SendAsync(request);
    }
}
