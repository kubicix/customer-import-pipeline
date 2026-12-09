using CustomerImport.Web.Contracts;

namespace CustomerImport.Web.Services;

/// <summary>
/// The rows of the error table: one filter, the pages loaded so far and the cursor for the next one. Changing the
/// filter starts over; an answer to a request made before that is dropped instead of mixing two filters' rows.
/// </summary>
public sealed class ErrorListing
{
    /// <summary>Rows per request. The browser never receives more than this at once (the Api would allow 500).</summary>
    public const int PageSize = 50;

    private readonly List<ImportRowErrorDto> _rows = [];

    /// <summary>Null shows every type; otherwise <see cref="RowErrorLabels.Validation"/> or <see cref="RowErrorLabels.Duplicate"/>.</summary>
    public string? Type { get; private set; }

    public IReadOnlyList<ImportRowErrorDto> Rows => _rows;

    /// <summary>Row number to pass as the next request's cursor; null before the first page and after the last one.</summary>
    public int? NextCursor { get; private set; }

    /// <summary>True once the first page of the current filter has arrived.</summary>
    public bool IsLoaded { get; private set; }

    public bool HasMore => NextCursor is not null;

    /// <summary>Changes with every <see cref="Reset"/>; a request remembers it and hands it back with its answer.</summary>
    public int Version { get; private set; }

    public void Reset(string? type)
    {
        Type = type;
        _rows.Clear();
        NextCursor = null;
        IsLoaded = false;
        Version++;
    }

    /// <summary>Adds a page that was asked for under <paramref name="version"/>; false when the filter changed since.</summary>
    public bool TryAppend(int version, ErrorPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (version != Version)
        {
            return false;
        }

        _rows.AddRange(page.Items);
        NextCursor = page.NextCursor;
        IsLoaded = true;
        return true;
    }
}
