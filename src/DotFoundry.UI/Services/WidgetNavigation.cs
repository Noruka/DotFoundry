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
/// A dónde lleva un widget del inicio: un indicador o un tramo de gráfico navegan a la lista de su tabla filtrada
/// (con los filtros en la dirección); una fila de una lista resumida abre su ficha; una
/// dirección se navega. Por circuito, como la navegación que usa. Una página que quien actúa no puede ejecutar
/// no es destino: el widget no se abre (y una fila sin ficha permitida abre la lista, si se puede).
/// </summary>
public sealed class WidgetNavigation(PageNavigation pages, NavigationManager navigation, IMetadataModelProvider models, IPermissions permissions)
{
    /// <summary>La lista que abre el widget: la declarada con <c>OpensPage</c> o, si no, la primera lista de su tabla.</summary>
    public PageMetadata? TargetPage(WidgetMetadata widget)
    {
        var model = models.Current;
        if (widget.Layout.OpensPageType is { } type)
            return Runnable(model.Pages.FirstOrDefault(p => p.ClrType == type));
        return widget.Table is { } table ? model.Pages.FirstOrDefault(p => p.Kind == PageKind.List && p.Table == table && permissions.CanRun(p.ClrType)) : null;
    }

    private PageMetadata? Runnable(PageMetadata? page) => page is not null && permissions.CanRun(page.ClrType) ? page : null;

    /// <summary>Si pulsar el widget lleva a algún sitio.</summary>
    public bool CanOpen(WidgetMetadata widget) => widget.Layout.OpensHref is not null || TargetPage(widget) is not null;

    /// <summary>Abre el destino del widget con sus filtros fijos y, si se pulsó un grupo del gráfico, el de ese grupo.</summary>
    public void Open(WidgetMetadata widget, ListFilter? extra = null) => Open(widget, extra is null ? [] : [extra]);

    /// <summary>Abre el destino del widget con sus filtros fijos y los del tramo pulsado (grupo, periodo o serie).</summary>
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

    /// <summary>Abre la ficha de una fila de una lista resumida; si su tabla no tiene ficha, el destino del widget.</summary>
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

    /// <summary>Una dirección fuera de la app de Blazor (el panel de trabajos, otro sitio) se carga entera.</summary>
    public static bool IsExternal(string href) => href.StartsWith("http", StringComparison.OrdinalIgnoreCase) || href.StartsWith("/jobs", StringComparison.Ordinal);
}
