namespace DotFoundry.UI.Services;

/// <summary>
/// El registro de la ficha que contiene una subpágina (las líneas de un documento), que la ficha pasa en cascada a sus
/// <c>ListView</c> incrustadas. La cabecera guarda sus cambios (y se inserta si es nueva) en
/// cuanto la subpágina la necesita: antes de añadir o editar una línea, de ejecutar una acción de la subpágina o de abrir
/// la ficha de una línea (Shiruka, 17/10/2026).
/// </summary>
public sealed class RecordHost(Func<Task<bool>> ensureSaved)
{
    /// <summary>Guarda lo pendiente de la cabecera; false si no se pudo (la ficha ya enseña el motivo) y la subpágina no sigue.</summary>
    public Task<bool> EnsureSavedAsync() => ensureSaved();
}
