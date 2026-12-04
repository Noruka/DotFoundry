using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Pages;

/// <summary>
/// El estado de las páginas abiertas en un circuito (03/12/2026): las propiedades <see cref="PageStateAttribute"/> de cada
/// clase de página, que se copian a cada instancia nueva (triggers, acciones, condiciones, <c>IAfterGetRecord</c>) y se
/// guardan tras cada trigger y cada acción. Vuelve a empezar al abrir la página (<see cref="IOnOpenPage"/>). Por circuito y
/// por clase de página: dos pestañas son dos circuitos.
/// </summary>
public sealed class PageStateStore
{
    private readonly Dictionary<Type, Dictionary<string, object?>> _state = [];

    /// <summary>El estado guardado de la página, o null si aún no hay.</summary>
    public IReadOnlyDictionary<string, object?>? Find(Type page) => _state.GetValueOrDefault(page);

    /// <summary>Olvida el estado de la página (al abrirla de nuevo).</summary>
    public void Reset(Type page) => _state.Remove(page);

    /// <summary>Pone el estado guardado en una instancia nueva de la página.</summary>
    public void Restore(object instance)
    {
        if (Find(instance.GetType()) is { } state)
            PageConditions.Restore(instance, state);
    }

    /// <summary>Guarda el estado de la instancia tras un trigger o una acción.</summary>
    public void Capture(object instance)
    {
        if (instance is PageDefinition && PageConditions.StateProperties(instance.GetType()).Any())
            _state[instance.GetType()] = PageConditions.Capture(instance);
    }

    /// <summary>
    /// Deja el estado junto a las filas, para las condiciones <c>Visible("Método")</c> y <c>Editable("Método")</c>, que se
    /// evalúan sin el circuito (en la interfaz, con la fila).
    /// </summary>
    public void Stamp(PageMetadata page, IEnumerable<TableEntity?> rows)
    {
        if (page.State.Count == 0) return;
        var state = Find(page.ClrType) ?? PageConditions.Capture(Activator.CreateInstance(page.ClrType)!);
        foreach (var row in rows)
            row?.SetPageVariable(PageConditions.StateKey(page.ClrType), state);
    }

    /// <summary>Copia el estado de una fila a otra (la guardada que el servidor relee para comprobar <c>Editable</c>).</summary>
    public static void CopyStamp(PageMetadata page, TableEntity from, TableEntity to)
    {
        if (page.State.Count > 0 && from.PageVariable(PageConditions.StateKey(page.ClrType)) is { } state)
            to.SetPageVariable(PageConditions.StateKey(page.ClrType), state);
    }
}
