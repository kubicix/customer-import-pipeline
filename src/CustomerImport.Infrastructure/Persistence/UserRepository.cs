using CustomerImport.Application.Abstractions;
using CustomerImport.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace CustomerImport.Infrastructure.Persistence;

public sealed class UserRepository(AppDbContext db) : IUserRepository
{
    // PostgreSQL '=' on varchar is case-sensitive, so "Admin" and "admin" are different users;
    // the unique index ux_users_user_name serves the lookup.
    public Task<User?> FindByUserNameAsync(string userName, CancellationToken ct) =>
        db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.UserName == userName, ct);
}
