using System.Net;
using System.Text;
using System.Text.Json;
using CustomerImport.Web.Contracts;
using CustomerImport.Web.Services;

namespace CustomerImport.UnitTests.Web;

public sealed class ImportApiClientTests
{
    // Test-only values; never real credentials.
    private const string Token = "test-only-token";
    private const string Password = "test-only-Passw0rd";

    private static readonly Uri _baseAddress = new("http://api.test/");

    private const string JobJson = """
        {
          "id": "01a22df9-6b28-77a3-9301-146a07d57482", "jobNumber": "IMP-20261130-000002",
          "fileName": "customers.csv", "fileSizeBytes": 10, "status": "Pending", "totalRows": null,
          "processedRows": 0, "successRows": 0, "failedRows": 0, "duplicateRows": 0, "progressPercent": 0,
          "failureCode": null, "failureReason": null, "uploadedAt": "2026-11-30T19:40:50.3388135+00:00",
          "startedAt": null, "completedAt": null
        }
        """;

    private readonly InMemorySessionStore _store = new();

    [Fact]
    public async Task Login_posts_credentials_and_returns_token()
    {
        var handler = new StubHandler(HttpStatusCode.OK,
            """{"accessToken":"test-only-token","expiresAt":"2026-12-01T10:00:00+00:00","role":"Operator"}""");
        var client = CreateClient(handler, new AuthSession(_store, TimeProvider.System));

        var response = await client.LoginAsync("operator", Password, CancellationToken.None);

        Assert.NotNull(response);
        Assert.Equal(Token, response.AccessToken);
        Assert.Equal("Operator", response.Role);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), response.ExpiresAt);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/v1/auth/login", request.Uri.AbsolutePath);
        Assert.Null(request.Authorization);
        using var body = JsonDocument.Parse(request.Body!);
        Assert.Equal("operator", body.RootElement.GetProperty("userName").GetString());
        Assert.Equal(Password, body.RootElement.GetProperty("password").GetString());
    }

    [Fact]
    public async Task Requests_carry_bearer_token()
    {
        var handler = new StubHandler(HttpStatusCode.OK,
            $$"""{"items":[{{JobJson}}],"page":2,"pageSize":20,"totalCount":21}""");
        var session = await SignedInSessionAsync();
        var client = CreateClient(handler, session);

        var page = await client.ListAsync("Failed", 2, 20, CancellationToken.None);

        Assert.Equal(21, page.TotalCount);
        Assert.Equal("IMP-20261130-000002", Assert.Single(page.Items).JobNumber);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("Bearer " + Token, request.Authorization);
        Assert.Equal("/api/v1/imports", request.Uri.AbsolutePath);
        Assert.Equal("?status=Failed&page=2&pageSize=20", request.Uri.Query);
    }

    [Fact]
    public async Task Unauthorized_response_clears_session()
    {
        var handler = new StubHandler(HttpStatusCode.Unauthorized,
            """{"status":401,"title":"Unauthorized","code":"UNAUTHORIZED"}""");
        var session = await SignedInSessionAsync();
        var client = CreateClient(handler, session);

        var error = await Assert.ThrowsAsync<ApiException>(
            () => client.GetAsync(Guid.NewGuid(), CancellationToken.None));

        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
        Assert.False(session.IsAuthenticated);
        Assert.Null(session.AccessToken);
        Assert.True(session.SessionExpired);
        Assert.Null(_store.Saved);
    }

    [Fact]
    public async Task Problem_details_detail_is_surfaced_as_error_message()
    {
        var handler = new StubHandler(HttpStatusCode.BadRequest,
            """{"status":400,"title":"Bad Request","detail":"Sunucudan gelen ayrıntı.","code":"SOME_NEW_CODE"}""");
        var client = CreateClient(handler, await SignedInSessionAsync());

        var error = await Assert.ThrowsAsync<ApiException>(
            () => client.ListErrorsAsync(Guid.NewGuid(), null, null, 50, CancellationToken.None));

        Assert.Equal("Sunucudan gelen ayrıntı.", error.Message);
        Assert.Equal("SOME_NEW_CODE", error.Code);
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
    }

    [Fact]
    public async Task Known_error_code_is_shown_in_turkish_before_detail()
    {
        // Framework errors carry English titles and often no detail; the code is the stable contract.
        var handler = new StubHandler(HttpStatusCode.BadRequest,
            """{"status":400,"title":"Bad Request","detail":"English detail","code":"INVALID_CURSOR"}""");
        var client = CreateClient(handler, await SignedInSessionAsync());

        var error = await Assert.ThrowsAsync<ApiException>(
            () => client.ListErrorsAsync(Guid.NewGuid(), null, 5, 50, CancellationToken.None));

        Assert.Equal(ApiErrorMessages.For("INVALID_CURSOR", null), error.Message);
        Assert.NotEqual("English detail", error.Message);
    }

    private static ImportApiClient CreateClient(StubHandler handler, AuthSession session) =>
        new(new HttpClient(handler) { BaseAddress = _baseAddress }, session);

    private async Task<AuthSession> SignedInSessionAsync()
    {
        var session = new AuthSession(_store, TimeProvider.System);
        await session.SignInAsync(
            new LoginResponse(Token, DateTimeOffset.UtcNow.AddHours(1), "Operator"), "operator");
        return session;
    }

    private sealed record CapturedRequest(HttpMethod Method, Uri Uri, string? Authorization, string? Body);

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new CapturedRequest(
                request.Method, request.RequestUri!, request.Headers.Authorization?.ToString(), content));

            var mediaType = status == HttpStatusCode.OK ? "application/json" : "application/problem+json";
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };
        }
    }

    private sealed class InMemorySessionStore : ISessionStore
    {
        public StoredSession? Saved { get; private set; }

        public Task SaveAsync(StoredSession session)
        {
            Saved = session;
            return Task.CompletedTask;
        }

        public Task<StoredSession?> LoadAsync() => Task.FromResult(Saved);

        public Task ClearAsync()
        {
            Saved = null;
            return Task.CompletedTask;
        }
    }
}
