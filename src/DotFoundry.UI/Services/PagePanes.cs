namespace DotFoundry.UI.Services;

/// <summary>
/// Si los paneles laterales de cada página (filtros y el panel de la página a la izquierda, FactBoxes a la derecha) están abiertos o plegados.
/// Se recuerda por página mientras dura la sesión del navegador (un servicio por circuito)
/// al volver a una página: los paneles de la página nacen abiertos y el de filtros, plegado.
/// </summary>
public sealed class PagePanes
{
    private readonly Dictionary<string, bool> _open = new(StringComparer.Ordinal);

    public bool IsOpen(string page, PaneSide side) => _open.TryGetValue(Key(page, side), out var open) ? open : side != PaneSide.Filters;

    public void Set(string page, PaneSide side, bool open) => _open[Key(page, side)] = open;

    private static string Key(string page, PaneSide side) => $"{page}:{side}";
}

/// <summary>Los paneles laterales: filtros (izquierda), FactBoxes (derecha) y el panel izquierdo de la página (<c>page.Start(...)</c>, 25/11/2026).</summary>
public enum PaneSide { Filters, FactBox, Start }
