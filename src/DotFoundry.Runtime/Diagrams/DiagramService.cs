using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Security;
using DotFoundry.Pages;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Diagrams;

/// <summary>Un nodo del diagrama: la fila, el valor de su campo clave (para los enlaces) y su posición guardada, si la tiene.</summary>
public sealed record DiagramNode(TableEntity Entity, object? Key, DiagramPoint? Saved);

/// <summary>Un enlace del diagrama: la fila de la tabla de enlaces (null si viene del campo padre), origen y destino por <c>SystemId</c> del nodo y su etiqueta.</summary>
public sealed record DiagramLink(TableEntity? Entity, Guid From, Guid To, string? Label);

/// <summary>Lo que pinta una página de diagrama: nodos, enlaces y si la tabla tenía más filas de las que caben.</summary>
public sealed record DiagramData(IReadOnlyList<DiagramNode> Nodes, IReadOnlyList<DiagramLink> Links, int Total, bool Truncated, bool CanEditLinks, bool CanDeleteLinks = false)
{
    /// <summary>Los nodos sin posición guardada, colocados con el algoritmo de la página junto a los demás.</summary>
    public IReadOnlyDictionary<Guid, DiagramPoint> Positions { get; init; } = new Dictionary<Guid, DiagramPoint>();
}

/// <summary>
/// Lo que necesita una página de diagrama: leer los nodos (con los permisos de tabla, como una lista) y sus enlaces, guardar
/// las posiciones que el usuario deja, olvidarlas, y crear o borrar enlaces en la tabla de enlaces. Las posiciones son una
/// tabla de sistema (<see cref="DiagramNodePosition"/>) que se escribe con el permiso de ejecutar la página, no con el de la tabla.
/// </summary>
public sealed class DiagramService(IDbContextFactory<PlatformDbContext> factory, TableService tables, IMetadataModelProvider models, IPermissions? permissions = null)
{
    private readonly IPermissions _permissions = permissions ?? AllowAllPermissions.Instance;

    /// <summary>Filtros fijos del diagrama como filtros de lista (los mismos nombres de operador que los widgets).</summary>
    public static IReadOnlyList<ListFilter> Filters(DiagramLayout diagram)
        => [.. diagram.Filters.Select(f => new ListFilter(f.Property.Name, Enum.Parse<ListOperator>(f.Operator.ToString()), f.Value, f.ValueEnd))];

    /// <summary>La tabla de enlaces del diagrama, o null si lee los enlaces de un campo padre o no los tiene.</summary>
    public TableMetadata? LinkTable(PageMetadata page)
        => page.Layout.Diagram?.Links is { } links ? models.Current.FindTable(links.LinkTable) : null;

    /// <summary>
    /// Nodos (hasta <see cref="DiagramLayout.MaxNodes"/>, en el orden de la página), posiciones guardadas y enlaces entre esos
    /// nodos. Los enlaces de una tabla que quien actúa no puede leer no se pintan. <paramref name="extraFilters"/> suma los
    /// filtros con los que se abrió la página (desde una acción).
    /// </summary>
    public async Task<DiagramData> LoadAsync(PageMetadata page, IReadOnlyList<ListFilter>? extraFilters = null, CancellationToken cancellationToken = default)
    {
        var diagram = page.Layout.Diagram ?? throw new ArgumentException($"{page.Name} is not a diagram page.", nameof(page));
        var table = page.Table;
        var key = MetadataCompiler.DiagramKey(table, diagram) ?? throw new InvalidOperationException($"{page.Name} has no key field.");
        var query = new ListQuery
        {
            Filters = [.. Filters(diagram), .. extraFilters ?? []],
            Sort = page.Layout.OrderBy is { } orderBy ? [new ListSort(orderBy.Name, page.Layout.OrderDescending)] : [],
            Take = diagram.MaxNodes,
        };
        var rows = await tables.ListAsync(table, query, count: true, cancellationToken);

        var ids = rows.Items.Select(e => e.SystemId).ToList();
        Dictionary<Guid, DiagramPoint> saved = [];
        if (ids.Count > 0)
        {
            await using var context = await factory.CreateDbContextAsync(cancellationToken);
            saved = await context.Set<DiagramNodePosition>().AsNoTracking()
                .Where(p => p.Diagram == page.Name && ids.Contains(p.Node))
                .ToDictionaryAsync(p => p.Node, p => new DiagramPoint(p.X, p.Y), cancellationToken);
        }

        var nodes = rows.Items.Select(e => new DiagramNode(e, key.GetValue(e), saved.TryGetValue(e.SystemId, out var point) ? point : null)).ToList();
        var byKey = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            if (node.Key is { } value) byKey.TryAdd(KeyText(value), node.Entity.SystemId);
        }

        var links = new List<DiagramLink>();
        var canEdit = false;
        var canDelete = false;
        if (diagram.Parent is { } parent)
        {
            var parentField = table.Field(parent);
            foreach (var node in nodes)
            {
                if (parentField.GetValue(node.Entity) is { } value && byKey.TryGetValue(KeyText(value), out var from) && from != node.Entity.SystemId)
                    links.Add(new DiagramLink(null, from, node.Entity.SystemId, null));
            }
        }
        else if (diagram.Links is { } layout && LinkTable(page) is { } linkTable && nodes.Count > 0 && _permissions.Can(linkTable.ClrType, TablePermission.Read))
        {
            var from = linkTable.Field(layout.From);
            var to = linkTable.Field(layout.To);
            var label = layout.Label is { } labelProperty ? linkTable.Field(labelProperty) : null;
            var keys = nodes.Where(n => n.Key is not null).Select(n => n.Key!).ToList();
            var linkRows = await tables.ListAsync(linkTable, new ListQuery { Filters = [TableQuery.AnyOf(from, keys)], Take = diagram.MaxNodes * 10 }, count: false, cancellationToken);
            foreach (var row in linkRows.Items)
            {
                if (from.GetValue(row) is not { } source || to.GetValue(row) is not { } target) continue;
                if (!byKey.TryGetValue(KeyText(source), out var sourceId) || !byKey.TryGetValue(KeyText(target), out var targetId)) continue;
                links.Add(new DiagramLink(row, sourceId, targetId, label is null ? null : FieldText(label, row)));
            }
            canEdit = diagram.Editable && _permissions.Can(linkTable.ClrType, TablePermission.Insert);
            canDelete = diagram.DeletableLinks && _permissions.Can(linkTable.ClrType, TablePermission.Delete);
        }

        var positions = DiagramArranger.Arrange(ids, [.. links.Select(l => (l.From, l.To))], diagram.Arrangement, DiagramSpacing.For(diagram));
        return new DiagramData(nodes, links, rows.Total, rows.Total > nodes.Count, canEdit, canDelete) { Positions = positions };
    }

    /// <summary>Guarda (o sustituye) la posición de los nodos indicados en este diagrama, para la empresa actual.</summary>
    public Task SavePositionsAsync(PageMetadata page, IReadOnlyDictionary<Guid, DiagramPoint> positions, CancellationToken cancellationToken = default)
    {
        _permissions.RequireRun(page.ClrType);
        if (positions.Count == 0) return Task.CompletedTask;
        return UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var ids = positions.Keys.ToList();
            var existing = await context.Set<DiagramNodePosition>().Where(p => p.Diagram == page.Name && ids.Contains(p.Node)).ToDictionaryAsync(p => p.Node, cancellationToken);
            foreach (var (node, point) in positions)
            {
                if (existing.TryGetValue(node, out var row))
                {
                    row.X = point.X;
                    row.Y = point.Y;
                }
                else
                {
                    context.Add(new DiagramNodePosition { Diagram = page.Name, Node = node, X = point.X, Y = point.Y });
                }
            }
        }, cancellationToken);
    }

    /// <summary>Olvida todas las posiciones guardadas del diagrama en la empresa actual: los nodos vuelven a colocarse solos.</summary>
    public Task ResetPositionsAsync(PageMetadata page, CancellationToken cancellationToken = default)
    {
        _permissions.RequireRun(page.ClrType);
        return UnitOfWorkScope.RunAsync(factory, async context =>
            context.RemoveRange(await context.Set<DiagramNodePosition>().Where(p => p.Diagram == page.Name).ToListAsync(cancellationToken)), cancellationToken);
    }

    /// <summary>
    /// Crea una fila en la tabla de enlaces entre dos nodos (sus campos origen y destino reciben el campo clave de cada uno),
    /// pasando por <c>OnInsert</c> y el permiso de insertar. Devuelve la fila guardada.
    /// </summary>
    public async Task<TableEntity> AddLinkAsync(PageMetadata page, TableEntity from, TableEntity to, CancellationToken cancellationToken = default)
    {
        var diagram = page.Layout.Diagram ?? throw new ArgumentException($"{page.Name} is not a diagram page.", nameof(page));
        var layout = diagram.Links ?? throw new InvalidOperationException($"{page.Name} has no link table.");
        if (!diagram.Editable) throw new PlatformException(T("This diagram does not allow creating links."));
        var linkTable = LinkTable(page) ?? throw new InvalidOperationException($"{layout.LinkTable.Name} is not an installed table.");
        var key = MetadataCompiler.DiagramKey(page.Table, diagram)!;
        var entity = EntityTools.New(linkTable);
        linkTable.Field(layout.From).SetValue(entity, key.GetValue(from));
        linkTable.Field(layout.To).SetValue(entity, key.GetValue(to));
        var saved = await tables.SaveAsync(linkTable, entity, null, cancellationToken);
        return saved.Entity;
    }

    /// <summary>Borra la fila de enlace (con <c>OnDelete</c> y el permiso de borrar).</summary>
    public async Task RemoveLinkAsync(PageMetadata page, Guid linkSystemId, CancellationToken cancellationToken = default)
    {
        var diagram = page.Layout.Diagram ?? throw new ArgumentException($"{page.Name} is not a diagram page.", nameof(page));
        if (!diagram.DeletableLinks) throw new PlatformException(T("This diagram does not allow deleting links."));
        var linkTable = LinkTable(page) ?? throw new InvalidOperationException($"{page.Name} has no link table.");
        await tables.DeleteAsync(linkTable, [linkSystemId], cancellationToken);
    }

    /// <summary>Texto con el que se comparan las claves (el mismo que usa el filtro <c>In</c>).</summary>
    private static string KeyText(object value) => value is IFormattable formattable ? formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture) : value.ToString() ?? string.Empty;

    private static string? FieldText(FieldMetadata field, TableEntity row)
    {
        var value = field.GetValue(row);
        if (value is null) return null;
        if (field.Enum is { } values)
            return values.CaptionOf(value);
        return value is IFormattable formattable ? formattable.ToString(null, System.Globalization.CultureInfo.CurrentCulture) : value.ToString();
    }
}
