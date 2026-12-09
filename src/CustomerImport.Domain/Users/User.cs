namespace CustomerImport.Domain.Users;

public sealed class User
{
    private User()
    {
    }

    public Guid Id { get; private set; }
    public string UserName { get; private set; } = string.Empty;
    public string PasswordHash { get; private set; } = string.Empty;
    public string Role { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }

    public static User Create(Guid id, string userName, string passwordHash, string role, DateTimeOffset now)
    {
        return new User
        {
            Id = id,
            UserName = userName,
            PasswordHash = passwordHash,
            Role = role,
            CreatedAt = now,
        };
    }
}
