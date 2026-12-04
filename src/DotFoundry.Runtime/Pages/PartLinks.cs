using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Security;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Pages;

/// <summary>
/// A subpage's links to its host record as filters (<c>subpage field = host value</c>), which filter the subpage and,
/// when a new card is opened from it with those filters, fill the new record.
/// </summary>
public static class PartLinks
{
    public static IReadOnlyList<ListFilter> Filters(IReadOnlyList<PartLink> links, TableEntity? host)
        => host is null ? [] : [.. links.Select(l => new ListFilter(l.PartProperty.Name, ListOperator.Equals, l.HostProperty.GetValue(host)))];

    /// <summary>Applies to a new record the equality filters its card was opened with (the subpage link's).</summary>
    public static void ApplyDefaults(TableEntity entity, IReadOnlyList<ListFilter>? filters)
    {
        foreach (var filter in filters ?? [])
        {
            if (filter.Operator != ListOperator.Equals || filter.Value is null) continue;
            var property = entity.GetType().GetProperty(filter.Property);
            if (property is null || !property.CanWrite) continue;
            property.SetValue(entity, TableQuery.Convert(filter.Value, property.PropertyType));
        }
    }
}

/// <summary>
/// Which of a page's subpages the acting user sees: installed ones whose page they can run and whose table they can read
/// (a subpage is just another page for permissions).
/// </summary>
public static class PageParts
{
    public static IReadOnlyList<(PagePartLayout Layout, PageMetadata Page)> Allowed(PageMetadata host, PartArea area, MetadataModel model, IPermissions permissions)
        => [.. host.Layout.Parts.Where(p => p.Area == area)
            .Select(p => (Layout: p, Page: model.FindPage(p.PartPageType.FullName!)))
            .Where(p => p.Page is not null && permissions.CanRun(p.Page.ClrType) && permissions.Can(p.Page.Table.ClrType, TablePermission.Read))
            .Select(p => (p.Layout, p.Page!))];

    public static bool Any(PageMetadata host, PartArea area, MetadataModel model, IPermissions permissions)
        => Allowed(host, area, model, permissions).Count > 0;
}
