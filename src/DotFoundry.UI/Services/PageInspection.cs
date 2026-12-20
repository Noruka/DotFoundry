using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.UI.Services;

/// <summary>
/// What page inspection (Ctrl+Alt+F1) shows: the open page, its current record and its filters. <c>PageHost</c> sets
/// the page; the route's card or list supplies the record and filters as functions, so the panel reads the state at
/// that moment rather than when the page opened, and raises <see cref="Updated"/> when the current record changes so
/// an open panel follows it.
/// </summary>
public sealed class PageInspection
{
    private object? _owner;
    private Func<TableEntity?>? _record;
    private Func<IReadOnlyList<ListFilter>>? _filters;

    public PageMetadata? Page { get; private set; }

    public TableEntity? Record => _record?.Invoke();

    public IReadOnlyList<ListFilter> Filters => _filters?.Invoke() ?? [];

    /// <summary>The page, its current record or its filters changed.</summary>
    public event Action? Updated;

    /// <summary>The follower's current record changed (another row selected, the record reloaded).</summary>
    public void Changed() => Updated?.Invoke();

    /// <summary>The address's page (null on home or an address without a page), with no record yet.</summary>
    public void Show(PageMetadata? page)
    {
        Page = page;
        _owner = null;
        _record = null;
        _filters = null;
        Changed();
    }

    /// <summary>The route's card or list: its current record and filters.</summary>
    public void Track(object owner, PageMetadata page, Func<TableEntity?> record, Func<IReadOnlyList<ListFilter>>? filters = null)
    {
        Page = page;
        _owner = owner;
        _record = record;
        _filters = filters;
        Changed();
    }

    /// <summary>
    /// When the follower unmounts; if another view already follows it (navigated to another page), it is left alone.
    /// </summary>
    public void Release(object owner)
    {
        if (!ReferenceEquals(owner, _owner)) return;
        _owner = null;
        _record = null;
        _filters = null;
        Changed();
    }
}
