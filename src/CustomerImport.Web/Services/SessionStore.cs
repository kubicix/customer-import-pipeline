using System.Security.Cryptography;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;

namespace CustomerImport.Web.Services;

/// <summary>What survives a page refresh: the token and who it belongs to.</summary>
internal sealed record StoredSession(string AccessToken, string UserName, string Role, DateTimeOffset ExpiresAt);

/// <summary>Where AuthSession keeps its state between circuits; an interface only so tests can keep it in memory.</summary>
internal interface ISessionStore
{
    Task SaveAsync(StoredSession session);

    Task<StoredSession?> LoadAsync();

    Task ClearAsync();
}

/// <summary>
/// The browser tab's sessionStorage, encrypted with Data Protection: the token never sits in localStorage or a cookie
/// and is gone when the tab closes. Needs JS interop, so it works only after the first interactive render.
/// </summary>
internal sealed class ProtectedSessionStore(ProtectedSessionStorage storage) : ISessionStore
{
    private const string Key = "customer-import.session";

    public async Task SaveAsync(StoredSession session) => await storage.SetAsync(Key, session);

    public async Task<StoredSession?> LoadAsync()
    {
        try
        {
            var result = await storage.GetAsync<StoredSession>(Key);
            return result.Success ? result.Value : null;
        }
        catch (CryptographicException)
        {
            // Encrypted with keys this host no longer has (e.g. the container restarted): treat as signed out.
            await ClearAsync();
            return null;
        }
    }

    public async Task ClearAsync() => await storage.DeleteAsync(Key);
}
