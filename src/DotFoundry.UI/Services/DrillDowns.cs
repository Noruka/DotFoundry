using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Security;
using DotFoundry.Tables;

namespace DotFoundry.UI.Services;

/// <summary>
/// Drill-down for calculated fields: clicking the value of a field that sums, counts or looks up another table opens
/// that table's list filtered by the calculation's filters, with the filters in the address. The list is the one in
/// <c>[Table(DrillDownPage = …)]</c> or the table's first list; with no list, or no permission to open it or read the
/// table, there is no link and the value renders as usual.
/// </summary>
public sealed class DrillDowns(IMetadataModelProvider models, TableService tables, IPermissions permissions, PageNavigation pages)
{
    /// <summary>The list the field opens, or null if it has no drill-down for the current user.</summary>
    public PageMetadata? Target(FieldMetadata field)
    {
        if (field.Flow is not { } flow)
            return null;
        if (models.Current.DrillDownPageFor(flow.Source) is not { } page)
            return null;
        return tables.CanOpen(page) && permissions.Can(flow.Source.ClrType, TablePermission.Read) ? page : null;
    }

    /// <summary>
    /// Opens the field's list filtered for the row (with the "Filter totals by" of <paramref name="scope"/>).
    /// </summary>
    public void Open(FieldMetadata field, TableEntity row, FlowScope? scope = null)
    {
        if (Target(field) is not { } page || FlowFields.DrillDownFilters(field, row, scope) is not { } filters)
            return;
        pages.OpenList(page, filters);
    }
}
