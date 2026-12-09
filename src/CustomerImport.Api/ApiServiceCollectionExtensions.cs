using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using CustomerImport.Api.Documentation;
using CustomerImport.Api.ErrorHandling;
using CustomerImport.Api.Health;
using CustomerImport.Api.Security;
using CustomerImport.Application;
using CustomerImport.Application.Abstractions;
using CustomerImport.Application.Imports;
using CustomerImport.Infrastructure;
using CustomerImport.Infrastructure.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace CustomerImport.Api;

/// <summary>The Api's whole composition in one place, so Program.cs stays a short list of steps.</summary>
public static class ApiServiceCollectionExtensions
{
    public static IServiceCollection AddApi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddApplication();
        services.AddInfrastructure(configuration);
        services.AddApiErrorHandling();
        services.AddApiOptions(configuration);
        services.AddApiAuthentication();
        services.AddApiCors(configuration);
        services.AddApiDocs();
        services.AddApiHealthChecks();

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, CurrentUser>();
        services.AddSingleton<LoginRateLimiter>();
        services.AddUploadRateLimiting();

        // Registered here, not in AddApplication: it needs ICurrentUser, which only the Api provides, and the Worker
        // host (which also calls AddApplication) validates every registration at startup in Development.
        // ImportQueryService needs ICurrentUser for the same reason; ErrorReportService only serves Api requests.
        services.AddScoped<UploadImportService>();
        services.AddScoped<ImportQueryService>();
        services.AddScoped<ErrorReportService>();

        return services;
    }

    // Every error answer is a ProblemDetails body with the request path, the trace id and a machine-readable code.
    private static void AddApiErrorHandling(this IServiceCollection services)
    {
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            context.ProblemDetails.Instance = context.HttpContext.Request.Path.Value;
            context.ProblemDetails.Extensions["traceId"] = Activity.Current?.Id ?? context.HttpContext.TraceIdentifier;

            // A specific code set by the endpoint or the handler stays; every other error gets its status's code.
            context.ProblemDetails.Extensions.TryAdd(
                "code", ApiErrorCodes.ForStatus(context.ProblemDetails.Status ?? context.HttpContext.Response.StatusCode));
        });
        services.AddExceptionHandler<GlobalExceptionHandler>();

        // By default only the Development environment throws for an unreadable request (malformed JSON, bad
        // parameter); elsewhere the framework answers 400 itself, with no body. Throwing sends it to our handler.
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
    }

    // ValidateOnStart: a missing or weak setting stops the Api at startup instead of failing the first request.
    private static void AddApiOptions(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ImportOptions>()
            .Bind(configuration.GetSection(ImportOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(o => o.HasStrongSigningKey, $"Jwt:SigningKey must be at least {JwtOptions.MinimumSigningKeyBytes} bytes (UTF-8).")
            .Validate(o => o.Lifetime > TimeSpan.Zero, "Jwt:Lifetime must be positive.")
            .ValidateOnStart();

        services.AddOptions<RateLimitOptions>()
            .Bind(configuration.GetSection(RateLimitOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
    }

    // One fixed one-minute window per user ("sub" claim). The limit is read from the validated RateLimitOptions.
    private static void AddUploadRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>()
            .Configure<IOptions<RateLimitOptions>>((limiter, limits) =>
            {
                var permitsPerMinute = limits.Value.UploadPerMinute;
                limiter.AddPolicy(RateLimitOptions.UploadPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                    context.User.FindFirstValue(JwtTokenService.SubjectClaim) ?? string.Empty,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = permitsPerMinute,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    }));

                // The default rejection is an empty 503; a client should see 429 with a ProblemDetails body.
                limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                limiter.OnRejected = WriteTooManyUploadsProblemAsync;
            });
    }

    private static async ValueTask WriteTooManyUploadsProblemAsync(OnRejectedContext context, CancellationToken ct)
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            var seconds = (int)Math.Ceiling(retryAfter.TotalSeconds);
            context.HttpContext.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        }

        var problemDetails = context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context.HttpContext,
            ProblemDetails =
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Çok fazla yükleme isteği.",
                Detail = "Lütfen bir dakika sonra tekrar deneyin.",
            },
        });
    }

    private static void AddApiAuthentication(this IServiceCollection services)
    {
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        // Configured from the validated JwtOptions, read when the first request is authenticated (after startup).
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((bearer, jwt) => ConfigureJwtBearer(bearer, jwt.Value));

        // Every endpoint requires a valid token unless it opts out with AllowAnonymous (only login does).
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
    }

    private static void ConfigureJwtBearer(JwtBearerOptions bearer, JwtOptions jwt)
    {
        // Keep the short JWT claim names ("sub", "role") instead of mapping them to long XML-namespace names.
        bearer.MapInboundClaims = false;
        bearer.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = jwt.CreateSigningKey(),
            // Only the algorithm we sign with; a token naming any other algorithm is rejected.
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            NameClaimType = JwtTokenService.NameClaim,
            RoleClaimType = JwtTokenService.RoleClaim,
        };
        bearer.Events = new JwtBearerEvents { OnChallenge = WriteUnauthorizedProblemAsync };
    }

    // The default challenge is an empty 401; this one carries a ProblemDetails body like every other error.
    private static async Task WriteUnauthorizedProblemAsync(JwtBearerChallengeContext context)
    {
        context.HandleResponse();
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.Headers.WWWAuthenticate = JwtBearerDefaults.AuthenticationScheme;

        var problemDetails = context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context.HttpContext,
            ProblemDetails =
            {
                Status = StatusCodes.Status401Unauthorized,
                Title = "Kimlik doğrulama gerekli.",
                Detail = "Geçerli bir erişim token'ı gönderin.",
            },
        });
    }
}
