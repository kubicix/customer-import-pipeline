using CustomerImport.Application.Abstractions;
using CustomerImport.Application.Auth;
using CustomerImport.Domain.Users;
using Microsoft.Extensions.Logging.Abstractions;

namespace CustomerImport.UnitTests.Auth;

public sealed class AuthServiceTests
{
    // Test-only value; never a real credential.
    private const string Password = "test-only-Passw0rd";

    private readonly CountingUserRepository _users = new();
    private readonly CountingPasswordVerifier _verifier = new();

    public static TheoryData<string, string> RejectedInput() => new()
    {
        { "user\0name", Password },
        { "user\tname", Password },
        { "user\nname", Password },
        { new string('a', 65), Password },
        { new string('a', 100_000), Password },
        { "operator", new string('p', 1025) },
        { "operator", new string('p', 5_000_000) },
    };

    [Theory]
    [MemberData(nameof(RejectedInput))]
    public async Task Malformed_user_name_or_password_is_a_failed_login_without_database_or_hashing(string userName, string password)
    {
        var token = await CreateService().LoginAsync(userName, password, CancellationToken.None);

        Assert.Null(token);
        Assert.Equal(0, _users.Lookups);
        Assert.Equal(0, _verifier.Checks);
    }

    [Fact]
    public async Task User_name_of_64_chars_and_password_of_1024_chars_are_still_checked()
    {
        var token = await CreateService().LoginAsync(new string('a', 64), new string('p', 1024), CancellationToken.None);

        Assert.Null(token);
        Assert.Equal(1, _users.Lookups);
        Assert.Equal(1, _verifier.Checks);
    }

    private AuthService CreateService() =>
        new(_users, _verifier, new UnusedTokenService(), NullLogger<AuthService>.Instance);

    private sealed class CountingUserRepository : IUserRepository
    {
        public int Lookups { get; private set; }

        public Task<User?> FindByUserNameAsync(string userName, CancellationToken ct)
        {
            Lookups++;
            return Task.FromResult<User?>(null);
        }
    }

    private sealed class CountingPasswordVerifier : IPasswordVerifier
    {
        public int Checks { get; private set; }

        public bool Verify(string passwordHash, string password)
        {
            Checks++;
            return false;
        }
    }

    private sealed class UnusedTokenService : ITokenService
    {
        public AccessToken Create(User user) => throw new InvalidOperationException("No token expected.");
    }
}
