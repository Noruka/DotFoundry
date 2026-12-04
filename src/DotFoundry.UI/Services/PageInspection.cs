using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.UI.Services;

/// <summary>
/// Lo que muestra la inspección de página (Ctrl+Alt+F1): la página abierta,
/// su registro en curso y sus filtros. <c>PageHost</c> fija la página; la ficha y la lista de la ruta dan el registro y los
/// filtros como funciones, para que el panel lea el estado de ese momento y no el de cuando se abrió la página.
/// </summary>
public sealed class PageInspection
{
    private object? _owner;
    private Func<TableEntity?>? _record;
    private Func<IReadOnlyList<ListFilter>>? _filters;

    public PageMetadata? Page { get; private set; }

    public TableEntity? Record => _record?.Invoke();

    public IReadOnlyList<ListFilter> Filters => _filters?.Invoke() ?? [];

    /// <summary>La página de la dirección (null en el inicio o en una dirección sin página), sin registro todavía.</summary>
    public void Show(PageMetadata? page)
    {
        Page = page;
        _owner = null;
        _record = null;
        _filters = null;
    }

    /// <summary>La ficha o la lista de la ruta: su registro en curso y sus filtros.</summary>
    public void Track(object owner, PageMetadata page, Func<TableEntity?> record, Func<IReadOnlyList<ListFilter>>? filters = null)
    {
        Page = page;
        _owner = owner;
        _record = record;
        _filters = filters;
    }

    /// <summary>Al desmontarse quien la seguía; si otra vista ya la sigue (se navegó a otra página), no se toca.</summary>
    public void Release(object owner)
    {
        if (!ReferenceEquals(owner, _owner)) return;
        _owner = null;
        _record = null;
        _filters = null;
    }
}
