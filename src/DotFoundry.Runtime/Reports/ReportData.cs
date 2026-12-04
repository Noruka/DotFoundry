using DotFoundry.Metadata;
using DotFoundry.Reports;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Reports;

/// <summary>
/// Lo que pide quien ejecuta un informe (13/11/2026): las opciones (una fila de su tabla virtual o null para los valores
/// por defecto) y los filtros de la petición por nivel del dataset, con la sintaxis de filtros.
/// </summary>
public sealed record ReportRequest
{
    /// <summary>Las opciones: una instancia de la clase de opciones del informe, o null.</summary>
    public object? Options { get; init; }

    /// <summary>Filtros por tabla del nivel y clave de campo (<see cref="FieldMetadata.Key"/>): <c>[typeof(Customer)]["No"] = "C0001..C0009"</c>.</summary>
    public IReadOnlyDictionary<Type, IReadOnlyDictionary<string, string>> Filters { get; init; } = new Dictionary<Type, IReadOnlyDictionary<string, string>>();

    /// <summary>Filas concretas del primer nivel por su <c>SystemId</c> (la ficha o la selección de la lista desde la que se abrió).</summary>
    public IReadOnlyList<Guid>? Records { get; init; }

    /// <summary>Los filtros de la tabla de un nivel (vacío si no tiene).</summary>
    public IReadOnlyDictionary<string, string> FiltersOf(Type entityType)
        => Filters.TryGetValue(entityType, out var filters) ? filters : new Dictionary<string, string>();
}

/// <summary>
/// El dataset de un informe ya leído: las filas de cada nivel colgadas de las de su padre, las opciones y el ámbito con
/// el que se evaluaron las columnas calculadas. Es lo que reciben los motores de PDF y Excel.
/// </summary>
public sealed class ReportData
{
    private readonly Dictionary<Guid, byte[]> _media = [];

    internal ReportData(ReportMetadata report, object options, ReportRequest request, string? companyName, string userName, DateTimeOffset now)
    {
        Report = report;
        Options = options;
        Request = request;
        CompanyName = companyName;
        UserName = userName;
        Now = now;
    }

    public ReportMetadata Report { get; }

    public object Options { get; }

    public ReportRequest Request { get; }

    public string? CompanyName { get; }

    public string UserName { get; }

    public DateTimeOffset Now { get; }

    /// <summary>El ámbito con el que el código del informe ve las opciones y la fila de cada padre (ver <see cref="Current"/>).</summary>
    public ReportScope Scope { get; internal set; } = null!;

    /// <summary>
    /// La fila que se está pintando o calculando: <see cref="ReportScope.Parent{TParent}"/> busca entre ella y sus padres. El
    /// motor la fija antes de evaluar un texto calculado de una sección.
    /// </summary>
    public ReportRow? Current { get; set; }

    /// <summary>Las filas de cada nivel de primer orden.</summary>
    public IReadOnlyDictionary<ReportItemMetadata, IReadOnlyList<ReportRow>> Roots { get; internal set; } = new Dictionary<ReportItemMetadata, IReadOnlyList<ReportRow>>();

    /// <summary>Cuántas filas se leyeron en total, de todos los niveles.</summary>
    public int RowCount { get; internal set; }

    /// <summary>Las filas de un nivel de primer orden.</summary>
    public IReadOnlyList<ReportRow> RowsOf(ReportItemMetadata item) => Roots.TryGetValue(item, out var rows) ? rows : [];

    /// <summary>Todas las filas de un nivel de cualquier profundidad, en el orden del informe (padre a padre).</summary>
    public IEnumerable<ReportRow> AllRowsOf(ReportItemMetadata item)
    {
        if (item.Parent is null)
            return RowsOf(item);
        return AllRowsOf(item.Parent).SelectMany(p => p.ChildrenOf(item));
    }

    /// <summary>Los filtros aplicados en la petición, como texto para la cabecera del diseño por defecto («Customer: No: C0001..C0009»).</summary>
    public IEnumerable<string> AppliedFilters()
    {
        foreach (var item in Report.AllItems)
        {
            var parts = Request.FiltersOf(item.Table.ClrType)
                .Where(f => !string.IsNullOrWhiteSpace(f.Value))
                .Select(f => $"{item.Table.FindField(f.Key)?.Caption ?? f.Key}: {f.Value}")
                .ToList();
            if (parts.Count > 0)
                yield return $"{item.Caption}: {string.Join(", ", parts)}";
        }
    }

    /// <summary>Los bytes de una imagen <c>[Media]</c> que el informe pinta (los carga el runtime antes de pintar), o null.</summary>
    public byte[]? Media(Guid id) => _media.GetValueOrDefault(id);

    internal void AddMedia(Guid id, byte[] content) => _media[id] = content;

    /// <summary>
    /// Resuelve una columna desde un nivel: del propio nivel o de uno de sus padres (las columnas de un padre repetidas en
    /// una hoja Excel, los campos de la cabecera en una sección del PDF). Null si no es de ninguno (el compilador lo impide).
    /// </summary>
    public static ReportColumnMetadata? Resolve(ReportItemMetadata from, ReportColumnRef column)
        => from.SelfAndAncestors.FirstOrDefault(i => i.Table.ClrType == column.EntityType)?.FindColumn(column);
}

/// <summary>Una fila de un nivel del dataset con sus columnas calculadas y las filas de sus niveles hijos.</summary>
public sealed class ReportRow
{
    private readonly Dictionary<ReportItemMetadata, IReadOnlyList<ReportRow>> _children = [];
    private readonly Dictionary<string, object?> _computed = new(StringComparer.Ordinal);

    internal ReportRow(ReportItemMetadata item, TableEntity entity, ReportRow? parent)
    {
        Item = item;
        Entity = entity;
        Parent = parent;
    }

    public ReportItemMetadata Item { get; }

    public TableEntity Entity { get; }

    public ReportRow? Parent { get; }

    /// <summary>Las filas de un nivel hijo que cuelgan de esta.</summary>
    public IReadOnlyList<ReportRow> ChildrenOf(ReportItemMetadata child) => _children.TryGetValue(child, out var rows) ? rows : [];

    internal void SetChildren(ReportItemMetadata child, IReadOnlyList<ReportRow> rows) => _children[child] = rows;

    internal void SetComputed(string name, object? value) => _computed[name] = value;

    /// <summary>El valor de una columna de su nivel (un campo o una calculada).</summary>
    public object? Value(ReportColumnMetadata column)
        => column.Field is { } field ? field.GetValue(Entity) : _computed.GetValueOrDefault(column.Computed!.Name);

    /// <summary>
    /// El valor de una columna de este nivel o de uno de sus padres: se sube por <see cref="Parent"/> hasta la fila de la
    /// tabla de la columna.
    /// </summary>
    public object? ValueOf(ReportColumnMetadata column)
    {
        for (var row = this; row is not null; row = row.Parent)
            if (row.Item == column.Item)
                return row.Value(column);
        return null;
    }

    /// <summary>Esta fila o la de un padre cuya tabla es <paramref name="entityType"/>, o null.</summary>
    public ReportRow? SelfOrAncestor(Type entityType)
    {
        for (var row = this; row is not null; row = row.Parent)
            if (row.Item.Table.ClrType == entityType)
                return row;
        return null;
    }

    public override string ToString() => $"{Item}: {Entity.SystemId}";
}
