using CustomerImport.Domain.Users;

namespace CustomerImport.Application.Abstractions;

/// <summary>A signed access token, when it stops being valid, and the role it carries.</summary>
public sealed record AccessToken(string Token, DateTimeOffset ExpiresAt, string Role);

/// <summary>Issues access tokens for users whose password has already been checked.</summary>
public interface ITokenService
{
    AccessToken Create(User user);
}
