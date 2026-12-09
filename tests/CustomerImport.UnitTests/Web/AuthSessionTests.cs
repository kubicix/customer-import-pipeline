using CustomerImport.Web.Contracts;
using CustomerImport.Web.Services;
using Microsoft.Extensions.Time.Testing;

namespace CustomerImport.UnitTests.Web;

public sealed class AuthSessionTests
{
    // Test-only value; never a real credential.
    private const string Token = "test-only-token";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly InMemorySessionStore _store = new();

    [Fact]
    public async Task Restore_drops_a_stored_session_past_its_expiry_and_marks_it_expired()
    {
        _store.Saved = new StoredSession(Token, "operator", "Operator", _time.GetUtcNow().AddMinutes(-1));
        var session = new AuthSession(_store, _time);

        await session.RestoreAsync();

        Assert.False(session.IsAuthenticated);
        Assert.Null(session.AccessToken);
        Assert.True(session.SessionExpired);
        Assert.Null(_store.Saved);
    }

    [Fact]
    public async Task Restore_keeps_a_stored_session_before_its_expiry()
    {
        _store.Saved = new StoredSession(Token, "operator", "Operator", _time.GetUtcNow().AddMinutes(1));
        var session = new AuthSession(_store, _time);

        await session.RestoreAsync();

        Assert.True(session.IsAuthenticated);
        Assert.Equal("operator", session.UserName);
        Assert.False(session.SessionExpired);
        Assert.NotNull(_store.Saved);
    }

    [Fact]
    public async Task Signing_in_clears_the_expired_flag()
    {
        _store.Saved = new StoredSession(Token, "operator", "Operator", _time.GetUtcNow());
        var session = new AuthSession(_store, _time);
        await session.RestoreAsync();

        await session.SignInAsync(new LoginResponse(Token, _time.GetUtcNow().AddHours(1), "Operator"), "operator");

        Assert.True(session.IsAuthenticated);
        Assert.False(session.SessionExpired);
    }

    private sealed class InMemorySessionStore : ISessionStore
    {
        public StoredSession? Saved { get; set; }

        public Task SaveAsync(StoredSession session)
        {
            Saved = session;
            return Task.CompletedTask;
        }

        public Task<StoredSession?> LoadAsync() => Task.FromResult(Saved);

        public Task ClearAsync()
        {
            Saved = null;
            return Task.CompletedTask;
        }
    }
}
