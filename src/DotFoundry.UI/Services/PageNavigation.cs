using BlazorBlueprint.Components;
using BlazorBlueprint.Primitives.DataGrid;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Data;
using DotFoundry.Tables;
using DotFoundry.UI.Pages;
using DotFoundry.UI.Shared;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.UI.Services;

/// <summary>
/// Opens pages by navigating: a row's card, a filtered list or a new card are addresses (<see cref="PageRoutes"/>), so
/// the browser's back button returns to the previous page and a link can be shared. "Back" on a card goes back
/// through history when the user came from another app page, and to the card's list when it was opened from a direct
/// link (there is nowhere to go back to). One per circuit.
/// </summary>
public sealed class PageNavigation : IDisposable
{
    private readonly NavigationManager _navigation;
    private readonly IJSRuntime _js;
    private readonly IMetadataModelProvider _models;
    private readonly DialogService _dialogs;
    private readonly ToastService _toasts;
    private int _depth;
    /// <summary>
    /// The addresses being switched to with <see cref="Replace"/> (they add no history entry), once per replacement. A
    /// list rather than a flag: two quick replacements (insert, then type another field right away) interleave with
    /// their notifications, and the second must still count as a replacement once the first has arrived.
    /// </summary>
    private readonly List<string> _replacing = [];

    public PageNavigation(NavigationManager navigation, IJSRuntime js, IMetadataModelProvider models, DialogService dialogs, ToastService toasts)
    {
        _navigation = navigation;
        _js = js;
        _models = models;
        _dialogs = dialogs;
        _toasts = toasts;
        _navigation.LocationChanged += OnLocationChanged;
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs e)
    {
        OpeningChild = false;
        if (!_replacing.Remove(e.Location))
            _depth++;
    }

    /// <summary>
    /// Changes the address without adding a history entry (a just-inserted row moves to its address, a legacy address
    /// is corrected). Does not count as navigation: "Back" must still know whether there is somewhere in the app to
    /// return to.
    /// </summary>
    public void Replace(string uri)
    {
        _replacing.Add(_navigation.ToAbsoluteUri(uri).ToString());
        _navigation.NavigateTo(uri, replace: true);
    }

    /// <summary>
    /// Navigating to that address only corrects the page's own address (<see cref="Replace"/>): the page is not left.
    /// </summary>
    public bool IsReplacing(string target) => _replacing.Contains(_navigation.ToAbsoluteUri(target).ToString());

    /// <summary>
    /// The navigation in progress opens a child page from the current one (a card from its list, a line, what an
    /// action requests): the page is not closing, so its <c>IOnQueryClosePage</c> is not called.
    /// </summary>
    public bool OpeningChild { get; private set; }

    /// <summary>The child navigation did not proceed (something prevented it).</summary>
    public void ChildCancelled() => OpeningChild = false;

    private void Child(string uri)
    {
        OpeningChild = true;
        _navigation.NavigateTo(uri);
    }

    /// <summary>
    /// How many in-app navigations this circuit has made (0: the page was opened from a direct link).
    /// </summary>
    public int Depth => _depth;

    public void OpenList(PageMetadata list, IReadOnlyList<ListFilter>? filters = null) => Child(PageRoutes.For(_models.Current, list, filters));

    public void OpenRecord(PageMetadata card, TableEntity row) => Child(AddressOf(card, row));

    /// <summary>A row's card, under the list the current address is on when that list shares the card.</summary>
    public string AddressOf(PageMetadata card, TableEntity row) => PageRoutes.For(_models.Current, card, row, CurrentList(card));

    /// <summary>The list a card belongs to here: the one in the current address or, failing that, the card's own.</summary>
    public PageMetadata? ListOf(PageMetadata card) => CurrentList(card) ?? PageRoutes.ListFor(_models.Current, card);

    private PageMetadata? CurrentList(PageMetadata card)
        => PageRoutes.ListAt(_models.Current, _navigation.ToBaseRelativePath(_navigation.Uri).Split('?', '#')[0], card);

    public void OpenRecord(PageMetadata card, Guid systemId) => Child(PageRoutes.For(_models.Current, card, systemId, CurrentList(card)));

    /// <summary>
    /// A card by its key value (single-field key or SystemId): what a list with <c>OpensCard</c> opens.
    /// </summary>
    public void OpenKey(PageMetadata card, object key) => Child(PageRoutes.ForKey(_models.Current, card, key, CurrentList(card)));

    /// <summary>
    /// A new record; the equality filters (a subpage's link) fill it. A card with <see cref="PageLayout.NewDialog"/> asks for
    /// its first values in a dialog over the current page and opens once created; any other opens empty.
    /// </summary>
    public void OpenNew(PageMetadata card, IReadOnlyList<ListFilter>? defaults = null)
    {
        if (card.Layout.NewDialog is not null)
            _ = CreateInDialogAsync(card, defaults);
        else
            Child(PageRoutes.ForNew(_models.Current, card, defaults, CurrentList(card)));
    }

    private async Task CreateInDialogAsync(PageMetadata card, IReadOnlyList<ListFilter>? defaults)
    {
        // Only Cancel and the close button discard: a stray click outside or Escape never loses what was typed.
        var result = await _dialogs.OpenAsync<ModalCardDialog>(
            new Dictionary<string, object?> { [nameof(ModalCardDialog.Page)] = card, [nameof(ModalCardDialog.Defaults)] = defaults },
            new DialogOpenOptions { Title = T("New {0}", card.Table.Caption.ToLowerInvariant()), Size = DialogSize.Large, PreventClose = true }.WithExit());
        if (result.Cancelled || result.GetData<TableEntity>() is not { } created) return;
        _toasts.Success(T("Row created."), card.Table.Caption);
        OpenRecord(card, created);
    }

    public void Open(PageMetadata page, Guid? systemId = null)
    {
        if (page.Kind == PageKind.Card)
        {
            if (systemId is { } id) OpenRecord(page, id); else OpenNew(page);
        }
        else
            OpenList(page);
    }

    /// <summary>
    /// Back: through browser history if the user came from within the app; otherwise to <paramref name="fallback"/>.
    /// </summary>
    public async Task BackAsync(string fallback)
    {
        if (_depth > 0)
        {
            _depth -= 2; // going back also raises LocationChanged
            await _js.InvokeVoidAsync("history.back");
        }
        else
            _navigation.NavigateTo(fallback);
    }

    public void Dispose() => _navigation.LocationChanged -= OnLocationChanged;
}

/// <summary>
/// Each list's grid state (column filters, sort, page) for the browser session, so returning from a card finds the
/// list as it was left. The selection is not kept. Filters go in their own state: in a paged list it is the grid's
/// own object; with infinite scroll, a separate one (see <c>ListView</c>).
/// </summary>
public sealed class ListStates
{
    private readonly Dictionary<string, (DataGridState<TableEntity> Grid, DataGridState<TableEntity> Filters)> _states = new(StringComparer.Ordinal);

    public (DataGridState<TableEntity> Grid, DataGridState<TableEntity> Filters)? Find(string page)
        => _states.TryGetValue(page, out var kept) ? kept : null;

    public void Keep(string page, DataGridState<TableEntity> grid, DataGridState<TableEntity> filters) => _states[page] = (grid, filters);

    public void Forget(string page)
    {
        _states.Remove(page);
        _searches.Remove(page);
    }

    // The search text is remembered with the rest, so returning from a card keeps the list searched.
    private readonly Dictionary<string, string> _searches = new(StringComparer.Ordinal);

    public string? SearchOf(string page) => _searches.GetValueOrDefault(page);

    public void KeepSearch(string page, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) _searches.Remove(page);
        else _searches[page] = text;
    }
}
