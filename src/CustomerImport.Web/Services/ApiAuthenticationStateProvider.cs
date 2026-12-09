using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace CustomerImport.Web.Services;

/// <summary>Presents AuthSession to Blazor (AuthorizeView, roles); the Api remains the authority on every call.</summary>
public sealed class ApiAuthenticationStateProvider : AuthenticationStateProvider, IDisposable
{
    private readonly AuthSession _session;

    public ApiAuthenticationStateProvider(AuthSession session)
    {
        _session = session;
        _session.Changed += OnSessionChanged;
    }

    public override Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        if (!_session.IsAuthenticated)
        {
            return Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity())));
        }

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, _session.UserName ?? ""), new Claim(ClaimTypes.Role, _session.Role ?? "")],
            authenticationType: "Bearer");
        return Task.FromResult(new AuthenticationState(new ClaimsPrincipal(identity)));
    }

    public void Dispose() => _session.Changed -= OnSessionChanged;

    private void OnSessionChanged() => NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());
}
