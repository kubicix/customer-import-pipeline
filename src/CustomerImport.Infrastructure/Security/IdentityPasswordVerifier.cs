using CustomerImport.Application.Abstractions;
using CustomerImport.Domain.Users;
using Microsoft.AspNetCore.Identity;

namespace CustomerImport.Infrastructure.Security;

/// <summary>Checks passwords against hashes written by the Migrator's PasswordHasher (PBKDF2, salted).</summary>
public sealed class IdentityPasswordVerifier : IPasswordVerifier
{
    private readonly PasswordHasher<User> _hasher = new();

    public bool Verify(string passwordHash, string password)
    {
        // The default PasswordHasher never reads its user argument (it exists for custom hashers), so none is passed.
        var result = _hasher.VerifyHashedPassword(null!, passwordHash, password);

        // SuccessRehashNeeded means the right password under an older hash format: still a successful login.
        return result != PasswordVerificationResult.Failed;
    }
}
