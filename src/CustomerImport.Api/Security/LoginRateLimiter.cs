using System.Net;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace CustomerImport.Api.Security;

/// <summary>
/// Limits login attempts per (client IP, user name) pair in fixed one-minute windows. The key needs the user name
/// from the request body, which the rate-limiting middleware cannot see, so the login handler calls this itself.
/// Keying on the user name too means one user locking themselves out does not lock out everyone behind the same
/// IP (all UI logins arrive from the single Web container).
/// </summary>
public sealed class LoginRateLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<string> _limiter;

    public LoginRateLimiter(IOptions<RateLimitOptions> options)
    {
        var permitsPerMinute = options.Value.LoginPerMinute;

        // Idle partitions are removed by the limiter itself, so random user names do not pile up in memory.
        _limiter = PartitionedRateLimiter.Create<string, string>(key => RateLimitPartition.GetFixedWindowLimiter(
            key,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitsPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));
    }

    /// <summary>Takes one attempt from the pair's quota; <c>IsAcquired</c> is false once the quota is spent.</summary>
    /// <remarks>The IP goes first in the key: it never contains '|', so no user name can make two pairs collide.</remarks>
    public RateLimitLease AttemptAcquire(IPAddress? clientIp, string userName) =>
        _limiter.AttemptAcquire($"{clientIp}|{userName}");

    public void Dispose() => _limiter.Dispose();
}
