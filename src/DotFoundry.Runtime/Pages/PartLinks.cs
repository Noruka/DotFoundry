using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Security;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Pages;

/// <summary>
/// Los enlaces de una subpágina con su registro anfitrión como filtros (<c>campo de la subpágina = valor del anfitrión</c>),
/// que filtran la subpágina y, al abrir una ficha nueva desde ella con esos filtros, rellenan el registro nuevo.
/// </summary>
public static class PartLinks
{
    public static IReadOnlyList<ListFilter> Filters(IReadOnlyList<PartLink> links, TableEntity? host)
        => host is null ? [] : [.. links.Select(l => new ListFilter(l.PartProperty.Name, ListOperator.Equals, l.HostProperty.GetValue(host)))];

    /// <summary>Aplica a un registro nuevo los filtros de igualdad con los que se abrió su ficha (los del enlace de la subpágina).</summary>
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
/// Qué subpáginas de una página ve quien actúa: las instaladas cuya página puede ejecutar y cuya tabla puede leer
/// (una subpágina es una página más a efectos de permisos).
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
