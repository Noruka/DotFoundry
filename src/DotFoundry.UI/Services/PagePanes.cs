namespace DotFoundry.UI.Services;

/// <summary>
/// Whether each page's side panes (filters and the page's left pane on the left, FactBoxes on the right) are open or
/// collapsed. Remembered per page for the browser session (a per-circuit service) when returning to a page; page
/// panes start open and the filter pane collapsed.
/// </summary>
public sealed class PagePanes
{
    private readonly Dictionary<string, bool> _open = new(StringComparer.Ordinal);

    public bool IsOpen(string page, PaneSide side) => _open.TryGetValue(Key(page, side), out var open) ? open : side != PaneSide.Filters;

    public void Set(string page, PaneSide side, bool open) => _open[Key(page, side)] = open;

    private static string Key(string page, PaneSide side) => $"{page}:{side}";
}

/// <summary>
/// The side panes: filters (left), FactBoxes (right) and the page's left pane (<c>page.Start(...)</c>).
/// </summary>
public enum PaneSide { Filters, FactBox, Start }
