using Microsoft.AspNetCore.Components;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime.RoleCenters;
using DotFoundry.Security;
using DotFoundry.Tables;

namespace DotFoundry.UI.Services;

/// <summary>
/// Where a home widget leads: a cue or a chart segment navigates to its table's list filtered (with the filters in the
/// address); a row of a summary list opens its card; an address is navigated to. Per circuit, like the navigation it
/// uses. A page the current user cannot run is not a target: the widget does not open (and a row without an allowed
/// card opens the list, if possible).
/// </summary>
public sealed class WidgetNavigation(PageNavigation pages, NavigationManager navigation, IMetadataModelProvider models, IPermissions permissions)
{
    /// <summary>
    /// The list the widget opens: the one declared with <c>OpensPage</c> or, failing that, the table's first list.
    /// </summary>
    public PageMetadata? TargetPage(WidgetMetadata widget)
    {
        var model = models.Current;
        if (widget.Layout.OpensPageType is { } type)
            return Runnable(model.Pages.FirstOrDefault(p => p.ClrType == type));
        return widget.Table is { } table ? model.Pages.FirstOrDefault(p => p.Kind == PageKind.List && p.Table == table && permissions.CanRun(p.ClrType)) : null;
    }

    private PageMetadata? Runnable(PageMetadata? page) => page is not null && permissions.CanRun(page.ClrType) ? page : null;

    /// <summary>Whether clicking the widget leads anywhere.</summary>
    public bool CanOpen(WidgetMetadata widget) => widget.Layout.OpensHref is not null || TargetPage(widget) is not null;

    /// <summary>
    /// Opens the widget's target with its fixed filters and, if a chart group was clicked, that group's.
    /// </summary>
    public void Open(WidgetMetadata widget, ListFilter? extra = null) => Open(widget, extra is null ? [] : [extra]);

    /// <summary>
    /// Opens the widget's target with its fixed filters and those of the clicked segment (group, period or series).
    /// </summary>
    public void Open(WidgetMetadata widget, IReadOnlyList<ListFilter> extra)
    {
        if (widget.Layout.OpensHref is { } href)
        {
            navigation.NavigateTo(href, forceLoad: IsExternal(href));
            return;
        }
        var page = TargetPage(widget);
        if (page is null) return;
        var filters = WidgetDataService.Filters(widget.Layout).ToList();
        filters.AddRange(extra);
        pages.OpenList(page, filters.Count == 0 ? null : filters);
    }

    /// <summary>Opens the card for a summary list row; if its table has no card, the widget's target.</summary>
    public void OpenRecord(WidgetMetadata widget, TableEntity row)
    {
        var model = models.Current;
        var list = TargetPage(widget);
        var card = Runnable(list is not null ? PageRoutes.CardFor(model, list) : null)
            ?? (widget.Table is { } table ? model.Pages.FirstOrDefault(p => p.Kind == PageKind.Card && p.Table == table && permissions.CanRun(p.ClrType)) : null);
        if (card is not null)
            pages.OpenRecord(card, row);
        else
            Open(widget);
    }

    /// <summary>An address outside the Blazor app (the jobs dashboard, another site) is loaded in full.</summary>
    public static bool IsExternal(string href) => href.StartsWith("http", StringComparison.OrdinalIgnoreCase) || href.StartsWith("/jobs", StringComparison.Ordinal);
}
