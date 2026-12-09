using CustomerImport.Web.Services;
using Microsoft.JSInterop;

namespace CustomerImport.UnitTests.Web;

public sealed class BrowserTimeTests
{
    private static readonly DateTimeOffset _first = new(2026, 11, 30, 21, 3, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _second = new(2026, 12, 1, 9, 15, 30, TimeSpan.Zero);

    [Fact]
    public async Task The_instants_reach_formatLocal_as_ONE_array_argument()
    {
        // Passing a string[] to a params object[] parameter spreads it into separate JS arguments (array covariance),
        // so formatLocal got a lone string and failed. The script expects a single array.
        var module = new FakeModule();
        var time = new BrowserTime(new FakeRuntime(module));

        await time.PrepareAsync([_first, _second]);

        var call = Assert.Single(module.Calls);
        Assert.Equal("formatLocal", call.Identifier);
        var argument = Assert.Single(call.Args!);
        var iso = Assert.IsType<string[]>(argument);
        Assert.Equal(2, iso.Length);
    }

    [Fact]
    public async Task Formatted_text_is_returned_for_the_same_instant_whatever_its_offset()
    {
        var module = new FakeModule { Respond = iso => iso.Select(s => "yerel " + s[..10]).ToArray() };
        var time = new BrowserTime(new FakeRuntime(module));

        await time.PrepareAsync([_first]);

        // The Api sends +00:00, a page could hold the same instant with another offset: it is the same key.
        Assert.Equal("yerel 2026-11-30", time.Format(_first));
        Assert.Equal("yerel 2026-11-30", time.Format(_first.ToOffset(TimeSpan.FromHours(3))));
    }

    [Fact]
    public async Task Each_instant_is_asked_for_once()
    {
        var module = new FakeModule();
        var time = new BrowserTime(new FakeRuntime(module));

        await time.PrepareAsync([_first]);
        await time.PrepareAsync([_first, _second]);
        await time.PrepareAsync([_first, _second]);

        Assert.Equal(2, module.Calls.Count);
        Assert.Single((string[])module.Calls[1].Args![0]!);
    }

    [Fact]
    public async Task When_the_script_fails_the_time_is_shown_in_utc()
    {
        var module = new FakeModule { Fail = true };
        var time = new BrowserTime(new FakeRuntime(module));

        await time.PrepareAsync([_first]);

        Assert.Equal("2026-11-30 21:03 UTC", time.Format(_first));
    }

    private sealed record Call(string Identifier, object?[]? Args);

    private sealed class FakeModule : IJSObjectReference
    {
        public List<Call> Calls { get; } = [];

        public Func<string[], string[]> Respond { get; init; } = iso => iso.Select(s => "yerel " + s).ToArray();

        public bool Fail { get; init; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            Calls.Add(new Call(identifier, args));
            if (Fail)
            {
                throw new JSException("boom");
            }

            // Like the real script: it maps over its first argument, which must be an array.
            var result = args is { Length: 1 } && args[0] is string[] iso ? Respond(iso) : throw new JSException("isoStrings.map is not a function");
            return ValueTask.FromResult((TValue)(object)result);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeRuntime(FakeModule module) : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            ValueTask.FromResult((TValue)(object)module);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);
    }
}
