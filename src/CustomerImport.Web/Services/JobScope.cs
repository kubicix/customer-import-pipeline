namespace CustomerImport.Web.Services;

/// <summary>
/// Everything the detail page does for one job id lives in one scope: its token is cancelled the moment the page is
/// given another id (or is left), so an answer that arrives later can be told apart and dropped.
/// </summary>
public sealed class JobScope : IDisposable
{
    private readonly CancellationTokenSource _cts;
    private bool _disposed;

    public JobScope(Guid id, CancellationToken pageToken)
    {
        Id = id;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(pageToken);
        Token = _cts.Token;
    }

    public Guid Id { get; }

    /// <summary>Cancelled by <see cref="Dispose"/> and when the page's own token is.</summary>
    public CancellationToken Token { get; }

    /// <summary>True when the page has to start over: nothing is loaded yet or the loaded job is another one.</summary>
    public static bool NeedsSwitch(JobScope? current, Guid id) => current is null || current.Id != id;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
    }
}
