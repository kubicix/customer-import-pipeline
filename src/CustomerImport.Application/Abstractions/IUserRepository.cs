using CustomerImport.Domain.Users;

namespace CustomerImport.Application.Abstractions;

public interface IUserRepository
{
    /// <summary>Exact (case-sensitive) match on the user name; null when no such user exists.</summary>
    Task<User?> FindByUserNameAsync(string userName, CancellationToken ct);
}
