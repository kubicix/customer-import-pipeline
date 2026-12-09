using System.Globalization;
using Microsoft.JSInterop;

namespace CustomerImport.Web.Services;

/// <summary>
/// Formats instants in the browser's own time zone with tr-TR conventions (the server container runs on UTC, so it
/// cannot do this itself). Call <see cref="PrepareAsync"/> with the instants about to be shown, then
/// <see cref="Format"/> while rendering; one JS call covers any number of values and each value is asked for once.
/// </summary>
public sealed class BrowserTime(IJSRuntime js) : IAsyncDisposable
{
    private readonly Dictionary<DateTimeOffset, string> _formatted = [];
    private IJSObjectReference? _module;

    public async Task PrepareAsync(IEnumerable<DateTimeOffset> values)
    {
        var missing = values.Distinct().Where(v => !_formatted.ContainsKey(v)).ToArray();
        if (missing.Length == 0)
        {
            return;
        }

        try
        {
            _module ??= await js.InvokeAsync<IJSObjectReference>("import", "./js/local-time.js");
            var iso = missing.Select(v => v.ToString("O", CultureInfo.InvariantCulture)).ToArray();
            // Wrapped in an object[] on purpose: a bare string[] would bind to the params array itself and reach the
            // script as one argument per instant instead of one array.
            var local = await _module.InvokeAsync<string[]>("formatLocal", new object[] { iso });
            for (var i = 0; i < missing.Length && i < local.Length; i++)
            {
                _formatted[missing[i]] = local[i];
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // Without JS the page still shows the time, in UTC and labelled as such (see Format).
        }
    }

    public string Format(DateTimeOffset value) =>
        _formatted.TryGetValue(value, out var text) ? text : Utc(value);

    internal static string Utc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC";

    public async ValueTask DisposeAsync()
    {
        if (_module is null)
        {
            return;
        }

        try
        {
            await _module.DisposeAsync();
        }
        catch (Exception ex) when (ex is JSDisconnectedException or OperationCanceledException)
        {
            // The circuit is already gone; nothing is left to release.
        }
    }
}
