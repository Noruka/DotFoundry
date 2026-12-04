using DotFoundry.Metadata;
using DotFoundry.Reports;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Reports;

/// <summary>
/// What the caller of a report asks for: the options (a row of its virtual table, or null for the defaults) and the
/// request filters per dataset item, in filter syntax.
/// </summary>
public sealed record ReportRequest
{
    /// <summary>The options: an instance of the report's options class, or null.</summary>
    public object? Options { get; init; }

    /// <summary>Filters by item table and field key (<see cref="FieldMetadata.Key"/>): <c>[typeof(Customer)]["No"] = "C0001..C0009"</c>.</summary>
    public IReadOnlyDictionary<Type, IReadOnlyDictionary<string, string>> Filters { get; init; } = new Dictionary<Type, IReadOnlyDictionary<string, string>>();

    /// <summary>Specific top-level rows by <c>SystemId</c> (the card or list selection the report was opened from).</summary>
    public IReadOnlyList<Guid>? Records { get; init; }

    /// <summary>The filters for an item's table (empty if it has none).</summary>
    public IReadOnlyDictionary<string, string> FiltersOf(Type entityType)
        => Filters.TryGetValue(entityType, out var filters) ? filters : new Dictionary<string, string>();
}

/// <summary>
/// A report dataset already read: each item's rows nested under their parent rows, the options and the scope the
/// computed columns were evaluated with. This is what the PDF and Excel engines receive.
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

    /// <summary>The scope through which report code sees the options and each parent row (see <see cref="Current"/>).</summary>
    public ReportScope Scope { get; internal set; } = null!;

    /// <summary>
    /// The row being rendered or computed: <see cref="ReportScope.Parent{TParent}"/> searches it and its parents. The
    /// engine sets it before evaluating a section's computed text.
    /// </summary>
    public ReportRow? Current { get; set; }

    /// <summary>The rows of each top-level item.</summary>
    public IReadOnlyDictionary<ReportItemMetadata, IReadOnlyList<ReportRow>> Roots { get; internal set; } = new Dictionary<ReportItemMetadata, IReadOnlyList<ReportRow>>();

    /// <summary>Total rows read, across all items.</summary>
    public int RowCount { get; internal set; }

    /// <summary>The rows of a top-level item.</summary>
    public IReadOnlyList<ReportRow> RowsOf(ReportItemMetadata item) => Roots.TryGetValue(item, out var rows) ? rows : [];

    /// <summary>All rows of an item at any depth, in report order (parent by parent).</summary>
    public IEnumerable<ReportRow> AllRowsOf(ReportItemMetadata item)
    {
        if (item.Parent is null)
            return RowsOf(item);
        return AllRowsOf(item.Parent).SelectMany(p => p.ChildrenOf(item));
    }

    /// <summary>The request filters as text for the default layout header ("Customer: No: C0001..C0009").</summary>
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

    /// <summary>The bytes of a <c>[Media]</c> image the report renders (the runtime loads them before rendering), or null.</summary>
    public byte[]? Media(Guid id) => _media.GetValueOrDefault(id);

    internal void AddMedia(Guid id, byte[] content) => _media[id] = content;

    /// <summary>
    /// Resolves a column from an item: its own or one of its parents' (a parent's columns repeated in an Excel sheet,
    /// header fields in a PDF section). Null if it belongs to neither (the compiler prevents that).
    /// </summary>
    public static ReportColumnMetadata? Resolve(ReportItemMetadata from, ReportColumnRef column)
        => from.SelfAndAncestors.FirstOrDefault(i => i.Table.ClrType == column.EntityType)?.FindColumn(column);
}

/// <summary>A dataset item row with its computed columns and the rows of its child items.</summary>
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

    /// <summary>The rows of a child item that hang from this row.</summary>
    public IReadOnlyList<ReportRow> ChildrenOf(ReportItemMetadata child) => _children.TryGetValue(child, out var rows) ? rows : [];

    internal void SetChildren(ReportItemMetadata child, IReadOnlyList<ReportRow> rows) => _children[child] = rows;

    internal void SetComputed(string name, object? value) => _computed[name] = value;

    /// <summary>The value of a column of its item (a field or a computed column).</summary>
    public object? Value(ReportColumnMetadata column)
        => column.Field is { } field ? field.GetValue(Entity) : _computed.GetValueOrDefault(column.Computed!.Name);

    /// <summary>
    /// The value of a column of this item or one of its parents: walks up <see cref="Parent"/> to the row of the column's
    /// table.
    /// </summary>
    public object? ValueOf(ReportColumnMetadata column)
    {
        for (var row = this; row is not null; row = row.Parent)
            if (row.Item == column.Item)
                return row.Value(column);
        return null;
    }

    /// <summary>This row or a parent row whose table is <paramref name="entityType"/>, or null.</summary>
    public ReportRow? SelfOrAncestor(Type entityType)
    {
        for (var row = this; row is not null; row = row.Parent)
            if (row.Item.Table.ClrType == entityType)
                return row;
        return null;
    }

    public override string ToString() => $"{Item}: {Entity.SystemId}";
}
