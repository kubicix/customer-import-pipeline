using System.ComponentModel.DataAnnotations;

namespace CustomerImport.Api.Security;

/// <summary>Request limits per minute, bound from the "RateLimit" section. Tests raise them so they never collide.</summary>
public sealed class RateLimitOptions
{
    public const string SectionName = "RateLimit";

    /// <summary>Name of the rate-limiting policy the upload endpoint requires.</summary>
    public const string UploadPolicy = "upload";

    /// <summary>Login attempts per user name and client IP.</summary>
    [Range(1, int.MaxValue)]
    public int LoginPerMinute { get; set; } = 5;

    /// <summary>Uploads per user (applied by the upload endpoint).</summary>
    [Range(1, int.MaxValue)]
    public int UploadPerMinute { get; set; } = 10;
}
