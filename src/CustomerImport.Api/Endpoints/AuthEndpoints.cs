using System.Globalization;
using System.Threading.RateLimiting;
using CustomerImport.Api.ErrorHandling;
using CustomerImport.Api.Security;
using CustomerImport.Application.Auth;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CustomerImport.Api.Endpoints;

public sealed record LoginRequest(string? UserName, string? Password);

public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresAt, string Role);

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        // The only anonymous endpoint; everything else falls under the authenticated-user fallback policy.
        app.MapPost("/api/v1/auth/login", LoginAsync)
            .AllowAnonymous()
            .WithName("Login")
            .WithSummary("Exchanges a user name and password for a Bearer token.")
            .WithTags("Auth")
            .Produces<LoginResponse>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return app;
    }

    private static async Task<Results<Ok<LoginResponse>, ValidationProblem, ProblemHttpResult>> LoginAsync(
        LoginRequest request,
        HttpContext httpContext,
        AuthService authService,
        LoginRateLimiter rateLimiter,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.UserName) || string.IsNullOrWhiteSpace(request.Password))
        {
            return TypedResults.ValidationProblem(
                new Dictionary<string, string[]> { ["credentials"] = ["Kullanıcı adı ve şifre zorunludur."] },
                extensions: new Dictionary<string, object?> { ["code"] = ApiErrorCodes.CredentialsRequired });
        }

        // Input that can never be a real login is answered before the rate limiter, so an over-long or odd user name
        // never becomes a limiter key. It costs no database call or hashing, so it needs no limit of its own.
        if (!AuthService.IsWellFormed(request.UserName, request.Password))
        {
            return LoginFailed();
        }

        // Checked before the database is touched, so rejected attempts cost no password hashing.
        using var lease = rateLimiter.AttemptAcquire(httpContext.Connection.RemoteIpAddress, request.UserName);
        if (!lease.IsAcquired)
        {
            return TooManyAttempts(httpContext.Response, lease);
        }

        var token = await authService.LoginAsync(request.UserName, request.Password, ct);
        if (token is null)
        {
            return LoginFailed();
        }

        return TypedResults.Ok(new LoginResponse(token.Token, token.ExpiresAt, token.Role));
    }

    // One answer for "no such user", "wrong password" and malformed input, so the response does not reveal which
    // user names exist or what the input rules are.
    private static ProblemHttpResult LoginFailed() =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status401Unauthorized,
            title: "Giriş başarısız.",
            detail: "Kullanıcı adı veya şifre hatalı.");

    private static ProblemHttpResult TooManyAttempts(HttpResponse response, RateLimitLease lease)
    {
        if (lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            var seconds = (int)Math.Ceiling(retryAfter.TotalSeconds);
            response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        }

        return TypedResults.Problem(
            statusCode: StatusCodes.Status429TooManyRequests,
            title: "Çok fazla giriş denemesi.",
            detail: "Lütfen bir dakika sonra tekrar deneyin.");
    }
}
