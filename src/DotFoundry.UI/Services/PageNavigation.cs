using BlazorBlueprint.Primitives.DataGrid;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Data;
using DotFoundry.Tables;

namespace DotFoundry.UI.Services;

/// <summary>
/// Abrir páginas navegando (Shiruka, 10/10/2026): la ficha de una fila, una lista filtrada o una ficha nueva son
/// direcciones (<see cref="PageRoutes"/>), así que el botón atrás del navegador vuelve a la página anterior y un enlace
/// se puede compartir. «Back» en una ficha vuelve por el historial cuando se llegó desde otra página de la app, y a la
/// lista de la ficha cuando se abrió por enlace directo (no hay a dónde volver). Uno por circuito.
/// </summary>
public sealed class PageNavigation : IDisposable
{
    private readonly NavigationManager _navigation;
    private readonly IJSRuntime _js;
    private readonly IMetadataModelProvider _models;
    private int _depth;
    /// <summary>
    /// Las direcciones a las que se está cambiando con <see cref="Replace"/> (no añaden una entrada al historial), una vez por
    /// reemplazo. Una lista y no un indicador: dos reemplazos seguidos (insertar y escribir otro campo enseguida) se cruzan con
    /// sus avisos, y el segundo tiene que seguir contando como reemplazo cuando el primero ya ha llegado.
    /// </summary>
    private readonly List<string> _replacing = [];

    public PageNavigation(NavigationManager navigation, IJSRuntime js, IMetadataModelProvider models)
    {
        _navigation = navigation;
        _js = js;
        _models = models;
        _navigation.LocationChanged += OnLocationChanged;
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs e)
    {
        OpeningChild = false;
        if (!_replacing.Remove(e.Location))
            _depth++;
    }

    /// <summary>
    /// Cambia la dirección sin añadir una entrada al historial (una fila recién insertada pasa a su dirección, una dirección
    /// antigua se corrige). No cuenta como navegación: «Back» tiene que seguir sabiendo si hay a dónde volver en la app.
    /// </summary>
    public void Replace(string uri)
    {
        _replacing.Add(_navigation.ToAbsoluteUri(uri).ToString());
        _navigation.NavigateTo(uri, replace: true);
    }

    /// <summary>La navegación a esa dirección solo corrige la de la página (<see cref="Replace"/>): no se sale de ella.</summary>
    public bool IsReplacing(string target) => _replacing.Contains(_navigation.ToAbsoluteUri(target).ToString());

    /// <summary>
    /// La navegación en curso abre una página hija desde la actual (una ficha desde su lista, una línea, lo que pide una
    /// acción): la página no se está cerrando, así que su <c>IOnQueryClosePage</c> no se llama (03/12/2026).
    /// </summary>
    public bool OpeningChild { get; private set; }

    /// <summary>La navegación hija no siguió (alguien la impidió).</summary>
    public void ChildCancelled() => OpeningChild = false;

    private void Child(string uri)
    {
        OpeningChild = true;
        _navigation.NavigateTo(uri);
    }

    /// <summary>Cuántas navegaciones dentro de la app lleva este circuito (0: la página se abrió por enlace directo).</summary>
    public int Depth => _depth;

    public void OpenList(PageMetadata list, IReadOnlyList<ListFilter>? filters = null) => Child(PageRoutes.For(_models.Current, list, filters));

    public void OpenRecord(PageMetadata card, TableEntity row) => Child(PageRoutes.For(_models.Current, card, row));

    public void OpenRecord(PageMetadata card, Guid systemId) => Child(PageRoutes.For(_models.Current, card, systemId));

    /// <summary>Una ficha por el valor de su clave (su clave de un campo o su SystemId): lo que abre una lista con <c>OpensCard</c>.</summary>
    public void OpenKey(PageMetadata card, object key) => Child(PageRoutes.ForKey(_models.Current, card, key));

    /// <summary>Una ficha nueva; los filtros de igualdad (el enlace de una subpágina) rellenan el registro nuevo.</summary>
    public void OpenNew(PageMetadata card, IReadOnlyList<ListFilter>? defaults = null) => Child(PageRoutes.For(_models.Current, card, defaults));

    public void Open(PageMetadata page, Guid? systemId = null)
    {
        if (page.Kind == PageKind.Card)
        {
            if (systemId is { } id) OpenRecord(page, id); else OpenNew(page);
        }
        else
            OpenList(page);
    }

    /// <summary>Atrás: por el historial del navegador si se llegó desde la app; si no, a <paramref name="fallback"/>.</summary>
    public async Task BackAsync(string fallback)
    {
        if (_depth > 0)
        {
            _depth -= 2; // la vuelta atrás también dispara LocationChanged
            await _js.InvokeVoidAsync("history.back");
        }
        else
            _navigation.NavigateTo(fallback);
    }

    public void Dispose() => _navigation.LocationChanged -= OnLocationChanged;
}

/// <summary>
/// El estado del grid de cada lista (filtros de columna, orden, página) mientras dura la sesión del navegador, para que al
/// volver de una ficha la lista esté como se dejó. La selección no se conserva. Los filtros van
/// en su propio estado: en una lista paginada es el mismo objeto que el del grid; con desplazamiento infinito, uno aparte
/// (ver <c>ListView</c>).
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

    // El texto de la lupa (03/12/2026): se recuerda con el resto, así al volver de una ficha la lista sigue buscada.
    private readonly Dictionary<string, string> _searches = new(StringComparer.Ordinal);

    public string? SearchOf(string page) => _searches.GetValueOrDefault(page);

    public void KeepSearch(string page, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) _searches.Remove(page);
        else _searches[page] = text;
    }
}
