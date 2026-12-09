using System.Globalization;
using CustomerImport.Application.Abstractions;
using CustomerImport.Domain.Users;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CustomerImport.Infrastructure.Security;

/// <summary>Issues HS256-signed JWTs carrying the user's id (sub), user name (name) and role (role).</summary>
public sealed class JwtTokenService(IOptions<JwtOptions> options, TimeProvider timeProvider) : ITokenService
{
    // Short JWT claim names; the Api reads them as they are (MapInboundClaims = false).
    public const string SubjectClaim = JwtRegisteredClaimNames.Sub;
    public const string NameClaim = JwtRegisteredClaimNames.Name;
    public const string RoleClaim = "role";

    private readonly JsonWebTokenHandler _handler = new();

    public AccessToken Create(User user)
    {
        var jwt = options.Value;

        // JWT times are whole seconds; rounding here makes ExpiresAt equal the token's exp claim exactly.
        var now = DateTimeOffset.FromUnixTimeSeconds(timeProvider.GetUtcNow().ToUnixTimeSeconds());
        var expiresAt = now + jwt.Lifetime;

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = jwt.Issuer,
            Audience = jwt.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            Claims = new Dictionary<string, object>
            {
                [SubjectClaim] = user.Id.ToString("D", CultureInfo.InvariantCulture),
                [NameClaim] = user.UserName,
                [RoleClaim] = user.Role,
            },
            SigningCredentials = new SigningCredentials(jwt.CreateSigningKey(), SecurityAlgorithms.HmacSha256),
        };

        return new AccessToken(_handler.CreateToken(descriptor), expiresAt, user.Role);
    }
}
