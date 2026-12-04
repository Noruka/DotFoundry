using DotFoundry.Tables;

namespace DotFoundry.UI.Services;

/// <summary>
/// La fila seleccionada de cada ListPart de una página (por el nombre de la parte en el árbol), para las subpáginas que la
/// siguen con <c>.FromPart(...)</c> (25/11/2026): el FactBox del artículo de la línea elegida. Una instancia por página
/// pintada (la ficha o la lista la crea y la pasa al contenido y a los paneles); avisa con <see cref="Changed"/>.
/// </summary>
public sealed class PartSelections
{
    private readonly Dictionary<string, TableEntity?> _rows = new(StringComparer.Ordinal);

    public event Action? Changed;

    public TableEntity? Get(string part) => _rows.GetValueOrDefault(part);

    public void Set(string part, TableEntity? row)
    {
        if (_rows.TryGetValue(part, out var current) && ReferenceEquals(current, row)) return;
        _rows[part] = row;
        Changed?.Invoke();
    }

    /// <summary>Olvida todo: el registro de la página cambió y sus subpáginas vuelven a empezar.</summary>
    public void Clear()
    {
        if (_rows.Count == 0) return;
        _rows.Clear();
        Changed?.Invoke();
    }
}
