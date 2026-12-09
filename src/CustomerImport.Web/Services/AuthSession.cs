using CustomerImport.Web.Contracts;

namespace CustomerImport.Web.Services;

/// <summary>
/// The signed-in user of one circuit (registered scoped). The token is kept in the tab's protected sessionStorage, so
/// a refresh restores it; RestoreAsync must run after the first render, when JS interop is available.
/// </summary>
public sealed class AuthSession
{
    private readonly ISessionStore _store;
    private readonly TimeProvider _time;
    private bool _restored;

    internal AuthSession(ISessionStore store, TimeProvider time)
    {
        _store = store;
        _time = time;
    }

    /// <summary>Raised after every sign-in, sign-out and restore.</summary>
    public event Action? Changed;

    public string? AccessToken { get; private set; }

    public string? UserName { get; private set; }

    public string? Role { get; private set; }

    public bool IsAuthenticated => AccessToken is not null;

    /// <summary>True when the session ended on its own: the API answered 401, or the stored token had expired on restore.</summary>
    public bool SessionExpired { get; private set; }

    public async Task SignInAsync(LoginResponse response, string userName)
    {
        ArgumentNullException.ThrowIfNull(response);
        var session = new StoredSession(response.AccessToken, userName, response.Role, response.ExpiresAt);
        Set(session);
        SessionExpired = false;
        _restored = true;
        await _store.SaveAsync(session);
        Changed?.Invoke();
    }

    public async Task SignOutAsync(bool expired = false)
    {
        Set(null);
        SessionExpired = expired;
        _restored = true;
        await _store.ClearAsync();
        Changed?.Invoke();
    }

    /// <summary>Loads the stored session once per circuit; a token past its expiry is dropped instead of restored.</summary>
    public async Task RestoreAsync()
    {
        if (_restored)
        {
            return;
        }

        _restored = true;
        var stored = await _store.LoadAsync();
        if (stored is not null && stored.ExpiresAt <= _time.GetUtcNow())
        {
            // Same outcome as a 401: the login page says the session ran out.
            await _store.ClearAsync();
            stored = null;
            SessionExpired = true;
        }

        Set(stored);
        Changed?.Invoke();
    }

    private void Set(StoredSession? session)
    {
        AccessToken = session?.AccessToken;
        UserName = session?.UserName;
        Role = session?.Role;
    }
}
