using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CustomerImport.Domain.Users;
using CustomerImport.IntegrationTests.Infrastructure;

namespace CustomerImport.IntegrationTests.Api;

[Collection("postgres")]
public sealed class AuthEndpointTests(PostgresFixture fixture)
{
    private const string LoginPath = "/api/v1/auth/login";
    private const string ProblemJson = "application/problem+json";

    // Test-only password for users seeded by these tests; never a real credential.
    private const string Password = "test-only-Passw0rd";

    [Fact]
    public async Task Login_with_valid_credentials_returns_token_that_authorizes_requests()
    {
        await using var factory = new ApiFactory(fixture);
        var user = await factory.SeedUserWithPasswordAsync(Roles.Operator, Password);
        using var client = factory.CreateClient();

        using var login = await client.PostAsJsonAsync(LoginPath, new { userName = user.UserName, password = Password });

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var body = await login.Content.ReadFromJsonAsync<LoginBody>();
        Assert.NotNull(body);
        Assert.Equal(Roles.Operator, body.Role);
        Assert.True(body.ExpiresAt > DateTimeOffset.UtcNow);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.AccessToken);
        using var response = await client.GetAsync(ApiFactory.ProtectedPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var caller = await response.Content.ReadFromJsonAsync<CallerBody>();
        Assert.Equal(new CallerBody(user.Id, IsAdmin: false), caller);
    }

    [Fact]
    public async Task Login_with_wrong_password_and_unknown_user_return_identical_401()
    {
        await using var factory = new ApiFactory(fixture);
        var user = await factory.SeedUserWithPasswordAsync(Roles.Admin, Password);
        using var client = factory.CreateClient();

        using var wrongPassword = await client.PostAsJsonAsync(
            LoginPath, new { userName = user.UserName, password = "not-the-password" });
        using var unknownUser = await client.PostAsJsonAsync(
            LoginPath, new { userName = $"nobody-{Guid.NewGuid():N}", password = Password });

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownUser.StatusCode);
        Assert.Equal(ProblemJson, wrongPassword.Content.Headers.ContentType?.MediaType);
        Assert.Equal(ProblemJson, unknownUser.Content.Headers.ContentType?.MediaType);

        // traceId differs per request by design; everything a caller could tell the two cases apart by must not.
        Assert.Equal(await ReadProblemAsync(wrongPassword), await ReadProblemAsync(unknownUser));
    }

    public static TheoryData<string> MalformedUserNames() => new()
    {
        "user\0name",
        "user\tname",
        new string('a', 65),
        new string('a', 100_000),
    };

    [Theory]
    [MemberData(nameof(MalformedUserNames))]
    public async Task Login_with_malformed_user_name_returns_the_same_401_as_an_unknown_user(string userName)
    {
        await using var factory = new ApiFactory(fixture);
        using var client = factory.CreateClient();

        using var malformed = await client.PostAsJsonAsync(LoginPath, new { userName, password = Password });
        using var unknownUser = await client.PostAsJsonAsync(
            LoginPath, new { userName = $"nobody-{Guid.NewGuid():N}", password = Password });

        Assert.Equal(HttpStatusCode.Unauthorized, malformed.StatusCode);
        Assert.Equal(ProblemJson, malformed.Content.Headers.ContentType?.MediaType);
        Assert.Equal(await ReadProblemAsync(unknownUser), await ReadProblemAsync(malformed));
    }

    [Fact]
    public async Task Login_with_oversized_password_returns_the_same_401_as_a_wrong_password()
    {
        await using var factory = new ApiFactory(fixture);
        var user = await factory.SeedUserWithPasswordAsync(Roles.Operator, Password);
        using var client = factory.CreateClient();

        using var oversized = await client.PostAsJsonAsync(
            LoginPath, new { userName = user.UserName, password = new string('p', 100_000) });
        using var wrongPassword = await client.PostAsJsonAsync(
            LoginPath, new { userName = user.UserName, password = "not-the-password" });

        Assert.Equal(HttpStatusCode.Unauthorized, oversized.StatusCode);
        Assert.Equal(await ReadProblemAsync(wrongPassword), await ReadProblemAsync(oversized));
    }

    [Fact]
    public async Task Malformed_user_names_never_become_rate_limiter_keys()
    {
        // Limit 1 per pair: if the malformed name were a key, the second attempt would already be a 429.
        await using var limited = new ApiFactory(fixture, loginPerMinute: 1);
        using var client = limited.CreateClient();
        var attempt = new { userName = "user\0name", password = Password };

        using var first = await client.PostAsJsonAsync(LoginPath, attempt);
        using var second = await client.PostAsJsonAsync(LoginPath, attempt);

        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
    }

    [Fact]
    public async Task Login_with_blank_user_name_returns_400_problem_details()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(LoginPath, new { userName = " ", password = Password });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Protected_endpoint_without_token_returns_401_problem_details()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(ApiFactory.ProtectedPath);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        Assert.Equal(401, (await ReadProblemAsync(response)).Status);
    }

    [Fact]
    public async Task Protected_endpoint_with_minted_admin_token_identifies_the_caller_as_admin()
    {
        await using var factory = new ApiFactory(fixture);
        using var client = await factory.CreateClientAsAsync(Roles.Admin);

        using var response = await client.GetAsync(ApiFactory.ProtectedPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var caller = await response.Content.ReadFromJsonAsync<CallerBody>();
        Assert.NotNull(caller);
        Assert.True(caller.IsAdmin);
    }

    [Fact]
    public async Task Login_attempts_over_the_limit_return_429()
    {
        // Its own factory with a low limit, so this test never spends the quota of the others.
        await using var limited = new ApiFactory(fixture, loginPerMinute: 2);
        using var client = limited.CreateClient();
        var attempt = new { userName = $"nobody-{Guid.NewGuid():N}", password = Password };

        using var first = await client.PostAsJsonAsync(LoginPath, attempt);
        using var second = await client.PostAsJsonAsync(LoginPath, attempt);
        using var third = await client.PostAsJsonAsync(LoginPath, attempt);

        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal(ProblemJson, third.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(third.Headers.RetryAfter);
    }

    private static async Task<ProblemBody> ReadProblemAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        return new ProblemBody(
            root.GetProperty("status").GetInt32(),
            root.GetProperty("title").GetString(),
            root.TryGetProperty("detail", out var detail) ? detail.GetString() : null,
            root.TryGetProperty("type", out var type) ? type.GetString() : null);
    }

    private sealed record LoginBody(string AccessToken, DateTimeOffset ExpiresAt, string Role);

    private sealed record CallerBody(Guid Id, bool IsAdmin);

    private sealed record ProblemBody(int Status, string? Title, string? Detail, string? Type);
}
