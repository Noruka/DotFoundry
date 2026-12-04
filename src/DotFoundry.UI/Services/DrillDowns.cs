using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Security;
using DotFoundry.Tables;

namespace DotFoundry.UI.Services;

/// <summary>
/// El drill-down de los campos calculados (03/12/2026, punto 4.2 del repaso): pulsar el valor de un campo que suma, cuenta o
/// lee otra tabla abre la lista de esa tabla filtrada por los filtros del cálculo, con los filtros en la dirección. La lista
/// es la de <c>[Table(DrillDownPage = …)]</c> o la primera de la tabla; sin lista, o sin permiso para abrirla o leer la tabla,
/// no hay enlace y el valor se pinta como siempre.
/// </summary>
public sealed class DrillDowns(IMetadataModelProvider models, TableService tables, IPermissions permissions, PageNavigation pages)
{
    /// <summary>La lista que abre el campo, o null si no tiene drill-down para quien la mira.</summary>
    public PageMetadata? Target(FieldMetadata field)
    {
        if (field.Flow is not { } flow)
            return null;
        if (models.Current.DrillDownPageFor(flow.Source) is not { } page)
            return null;
        return tables.CanOpen(page) && permissions.Can(flow.Source.ClrType, TablePermission.Read) ? page : null;
    }

    /// <summary>Abre la lista del campo filtrada para la fila (con los «Filter totals by» de <paramref name="scope"/>).</summary>
    public void Open(FieldMetadata field, TableEntity row, FlowScope? scope = null)
    {
        if (Target(field) is not { } page || FlowFields.DrillDownFilters(field, row, scope) is not { } filters)
            return;
        pages.OpenList(page, filters);
    }
}
