using CustomerImport.Web.Components;
using CustomerImport.Web.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Options;
using MudBlazor;
using MudBlazor.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddMudServices(config =>
{
    config.SnackbarConfiguration.PositionClass = Defaults.Classes.Position.BottomRight;
    config.SnackbarConfiguration.PreventDuplicates = true;
    config.SnackbarConfiguration.VisibleStateDuration = 6000;
});

builder.Services.AddOptions<ApiOptions>()
    .Bind(builder.Configuration.GetSection(ApiOptions.SectionName))
    .Validate(
        o => o.InternalBaseUrl is { IsAbsoluteUri: true } && o.PublicBaseUrl is { IsAbsoluteUri: true },
        "Api:InternalBaseUrl and Api:PublicBaseUrl must be absolute URLs.")
    .ValidateOnStart();

// One AuthSession per circuit; its token lives in the tab's protected sessionStorage, never in localStorage.
builder.Services.AddScoped<ISessionStore, ProtectedSessionStore>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped(sp => new AuthSession(sp.GetRequiredService<ISessionStore>(), sp.GetRequiredService<TimeProvider>()));
builder.Services.AddScoped<BrowserTime>();
builder.Services.AddScoped<AuthenticationStateProvider, ApiAuthenticationStateProvider>();
builder.Services.AddAuthorizationCore();
builder.Services.AddCascadingAuthenticationState();

builder.Services.AddHttpClient<ImportApiClient>((sp, client) =>
    client.BaseAddress = sp.GetRequiredService<IOptions<ApiOptions>>().Value.InternalBaseUrl);

var app = builder.Build();

// Dates and numbers on the page are formatted for Turkish readers; anything sent to the Api uses InvariantCulture.
app.UseRequestLocalization(new RequestLocalizationOptions()
    .SetDefaultCulture("tr-TR")
    .AddSupportedCultures("tr-TR")
    .AddSupportedUICultures("tr-TR"));
// Unknown paths render the NotFound page inside the app shell instead of an empty 404.
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();
app.MapGet("/health/live", () => "Healthy");
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();
