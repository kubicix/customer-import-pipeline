using System.ComponentModel.DataAnnotations;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace CustomerImport.Infrastructure.Security;

/// <summary>
/// Access-token settings, bound from the "Jwt" section. The signing key comes from the environment
/// (Jwt__SigningKey), never from appsettings; the Api refuses to start without a key of at least 32 bytes.
/// </summary>
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    /// <summary>HS256 needs a key at least as long as its 256-bit output.</summary>
    public const int MinimumSigningKeyBytes = 32;

    [Required]
    public string Issuer { get; set; } = string.Empty;

    [Required]
    public string Audience { get; set; } = string.Empty;

    [Required]
    public string SigningKey { get; set; } = string.Empty;

    public TimeSpan Lifetime { get; set; } = TimeSpan.FromHours(1);

    public bool HasStrongSigningKey => Encoding.UTF8.GetByteCount(SigningKey) >= MinimumSigningKeyBytes;

    /// <summary>Signing and validation both build the key here, so the two cannot drift apart.</summary>
    public SymmetricSecurityKey CreateSigningKey() => new(Encoding.UTF8.GetBytes(SigningKey));
}
