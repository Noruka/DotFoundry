using DotFoundry.Tables;

namespace DotFoundry.UI.Services;

/// <summary>
/// The selected row of each ListPart on a page (by the part's name in the tree), for subpages that follow it with
/// <c>.FromPart(...)</c>: e.g. the item FactBox for the selected line. One instance per rendered page (the card or
/// list creates it and passes it to the content and panes); notifies through <see cref="Changed"/>.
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

    /// <summary>Forgets everything: the page's record changed and its subpages start over.</summary>
    public void Clear()
    {
        if (_rows.Count == 0) return;
        _rows.Clear();
        Changed?.Invoke();
    }
}
