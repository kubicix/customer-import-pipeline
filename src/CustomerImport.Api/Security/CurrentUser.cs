using System.Globalization;
using System.Security.Claims;
using CustomerImport.Application.Abstractions;
using CustomerImport.Domain.Users;
using CustomerImport.Infrastructure.Security;

namespace CustomerImport.Api.Security;

/// <summary>Reads the caller from the validated token of the current request (claims "sub" and "role").</summary>
public sealed class CurrentUser(IHttpContextAccessor httpContextAccessor) : ICurrentUser
{
    public Guid Id => Guid.Parse(GetClaim(JwtTokenService.SubjectClaim), CultureInfo.InvariantCulture);

    public bool IsAdmin => GetClaim(JwtTokenService.RoleClaim) == Roles.Admin;

    // The fallback policy lets no unauthenticated request reach an endpoint, so a missing claim is a programming
    // error (e.g. ICurrentUser used on an anonymous endpoint), not a client error.
    private string GetClaim(string type)
    {
        var user = httpContextAccessor.HttpContext?.User
            ?? throw new InvalidOperationException("ICurrentUser is only available while handling an HTTP request.");

        return user.FindFirstValue(type)
            ?? throw new InvalidOperationException($"The access token has no '{type}' claim.");
    }
}
