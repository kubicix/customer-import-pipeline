using CustomerImport.Application.Abstractions;
using Microsoft.Extensions.Logging;

namespace CustomerImport.Application.Auth;

/// <summary>
/// Checks a user name and password and issues an access token. An unknown user and a wrong password look the same
/// to the caller: both return null, both run one password hash check, and both log the same line.
/// </summary>
public sealed partial class AuthService(
    IUserRepository users,
    IPasswordVerifier passwordVerifier,
    ITokenService tokenService,
    ILogger<AuthService> logger)
{
    // A PasswordHasher hash (same format and iteration count as real ones) of a random password that was thrown
    // away. Checking against it when the user does not exist costs as much time as a real check, so response
    // time does not reveal which user names exist. It is not a secret and matches no password.
    private const string NoSuchUserPasswordHash =
        "AQAAAAIAAYagAAAAENxo+9ZPmkzuNFlGwtZEea1nrkrFC4EwBKoBRvnL/DKp0jEcroMAs0ma6JYh7x0Vqg==";

    // users.user_name is varchar(64). A longer name cannot exist, and a NUL character cannot even be sent to PostgreSQL.
    private const int MaxUserNameLength = 64;

    // Far above any real password; it only keeps PBKDF2 from running on megabyte-sized input.
    private const int MaxPasswordLength = 1024;

    /// <summary>
    /// False for input that can never be a real login: a user name that is too long or contains a control character,
    /// or a password that is too long. Callers treat it exactly like a wrong password, without touching the database
    /// or the password hasher, so the response does not reveal the rule.
    /// </summary>
    public static bool IsWellFormed(string userName, string password) =>
        userName.Length <= MaxUserNameLength
        && password.Length <= MaxPasswordLength
        && !userName.Any(char.IsControl);

    /// <summary>The token for valid credentials; null for an unknown user or a wrong password.</summary>
    public async Task<AccessToken?> LoginAsync(string userName, string password, CancellationToken ct)
    {
        if (!IsWellFormed(userName, password))
        {
            LogLoginFailed(logger);
            return null;
        }

        var user = await users.FindByUserNameAsync(userName, ct);

        var passwordMatches = passwordVerifier.Verify(user?.PasswordHash ?? NoSuchUserPasswordHash, password);
        if (user is null || !passwordMatches)
        {
            LogLoginFailed(logger);
            return null;
        }

        return tokenService.Create(user);
    }

    // Deliberately without the user name, the password or the reason: logs must not tell the two cases apart.
    [LoggerMessage(Level = LogLevel.Warning, Message = "Login failed")]
    private static partial void LogLoginFailed(ILogger logger);
}
