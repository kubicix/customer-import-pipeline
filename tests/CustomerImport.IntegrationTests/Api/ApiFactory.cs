extern alias api;

using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using CustomerImport.Application.Abstractions;
using CustomerImport.Domain.Users;
using CustomerImport.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CustomerImport.IntegrationTests.Api;

/// <summary>
/// The real Api (Program.cs) against the test PostgreSQL container. Rate limits default to 10,000 so tests never
/// spend each other's quota; the 429 test passes its own low limit, the 413 test its own small file size limit.
/// Dispose it to remove the temp storage folder.
/// </summary>
public sealed class ApiFactory(PostgresFixture fixture, int loginPerMinute = 10_000, long? maxFileSizeBytes = null)
    : WebApplicationFactory<api::Program>
{
    /// <summary>A route that exists only in this test host; no production route is added for the tests.</summary>
    public const string ProtectedPath = "/api/v1/test/protected";

    private readonly string _storagePath = Path.Combine(Path.GetTempPath(), $"api-tests-{Guid.NewGuid():N}");

    // A fresh random key per factory, so no signing secret is ever written into the repository.
    private readonly string _signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));

    /// <summary>The temp folder this host stores uploads in.</summary>
    public string StoragePath => _storagePath;

    /// <summary>Seeds a user of the given role and returns a client that sends a token minted for it.</summary>
    public async Task<HttpClient> CreateClientAsAsync(string role)
    {
        var userId = await fixture.SeedUserAsync(role);
        await using var db = fixture.CreateDbContext();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);

        // Minted directly, not through the login endpoint, so helper calls never touch the login rate limit.
        var token = Services.GetRequiredService<ITokenService>().Create(user);

        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        return client;
    }

    /// <summary>Seeds a user whose hash is a real PasswordHasher hash of <paramref name="password"/>.</summary>
    public async Task<User> SeedUserWithPasswordAsync(string role, string password)
    {
        var draft = User.Create(Guid.CreateVersion7(), $"{role}-{Guid.NewGuid():N}", string.Empty, role, DateTimeOffset.UtcNow);
        var hash = new PasswordHasher<User>().HashPassword(draft, password);
        var user = User.Create(draft.Id, draft.UserName, hash, role, draft.CreatedAt);

        await using var db = fixture.CreateDbContext();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_storagePath);

        // UseSetting feeds host configuration, which Program.cs already sees while it registers services.
        builder.UseSetting("ConnectionStrings:Postgres", fixture.ConnectionString);
        builder.UseSetting("Import:StoragePath", _storagePath);
        builder.UseSetting("Jwt:SigningKey", _signingKey);
        builder.UseSetting("RateLimit:LoginPerMinute", loginPerMinute.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("RateLimit:UploadPerMinute", "10000");
        builder.UseSetting("Api:ExposeDocs", "true");
        if (maxFileSizeBytes is { } maxBytes)
        {
            builder.UseSetting("Import:MaxFileSizeBytes", maxBytes.ToString(CultureInfo.InvariantCulture));
        }

        builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, ProtectedTestRouteFilter>());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_storagePath))
        {
            Directory.Delete(_storagePath, recursive: true);
        }
    }

    /// <summary>
    /// Adds <see cref="ProtectedPath"/> in front of the app's pipeline, on a branch taken only for that path, so the
    /// app's own routes are untouched. The route has no auth metadata: the app's fallback policy is what protects it.
    /// It returns what <see cref="ICurrentUser"/> read from the token.
    /// </summary>
    private sealed class ProtectedTestRouteFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.MapWhen(context => context.Request.Path == ProtectedPath, branch =>
            {
                branch.UseRouting();
                branch.UseAuthentication();
                branch.UseAuthorization();
                // Left out of the OpenAPI document: the test route is not part of the product's API.
                branch.UseEndpoints(endpoints => endpoints.MapGet(
                    ProtectedPath, (ICurrentUser user) => new { user.Id, user.IsAdmin }).ExcludeFromDescription());
            });
            next(app);
        };
    }
}
