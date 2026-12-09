using CustomerImport.Web.Services;

namespace CustomerImport.UnitTests.Web;

public sealed class JobScopeTests
{
    private static readonly Guid _a = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid _b = Guid.Parse("00000000-0000-0000-0000-00000000000b");

    [Fact]
    public void A_page_with_nothing_loaded_has_to_start()
    {
        Assert.True(JobScope.NeedsSwitch(null, _a));
    }

    [Fact]
    public void The_same_id_keeps_the_scope_and_another_id_replaces_it()
    {
        using var scope = new JobScope(_a, CancellationToken.None);

        Assert.False(JobScope.NeedsSwitch(scope, _a));
        Assert.True(JobScope.NeedsSwitch(scope, _b));
    }

    [Fact]
    public void Switching_cancels_whatever_the_old_scope_still_has_in_flight()
    {
        var old = new JobScope(_a, CancellationToken.None);
        var token = old.Token;

        old.Dispose();

        Assert.True(token.IsCancellationRequested);
        Assert.Equal(_a, old.Id);
    }

    [Fact]
    public void A_new_scope_is_not_cancelled_by_the_old_one()
    {
        var old = new JobScope(_a, CancellationToken.None);
        using var next = new JobScope(_b, CancellationToken.None);

        old.Dispose();

        Assert.False(next.Token.IsCancellationRequested);
    }

    [Fact]
    public void Leaving_the_page_cancels_the_scope()
    {
        using var page = new CancellationTokenSource();
        using var scope = new JobScope(_a, page.Token);

        page.Cancel();

        Assert.True(scope.Token.IsCancellationRequested);
    }

    [Fact]
    public void Disposing_twice_is_harmless()
    {
        var scope = new JobScope(_a, CancellationToken.None);

        scope.Dispose();
        scope.Dispose();

        Assert.True(scope.Token.IsCancellationRequested);
    }
}
