
namespace DotFoundry.Metadata;

/// <summary>
/// A compiled declarative query: its data items in order (the first one is the <c>From</c>), its columns (the row's
/// fields), the filter fields applied before grouping, the column filters (applied after) and the sort order with its limit.
/// </summary>
public sealed class QueryMetadata
{
    public QueryMetadata(Type definition, IReadOnlyList<QueryDataItemMetadata> dataItems, IReadOnlyList<QueryColumnMetadata> columns,
        IReadOnlyList<QueryFilterFieldMetadata> filterFields, IReadOnlyList<QueryFieldFilter> having, IReadOnlyList<(FieldMetadata Column, bool Descending)> order, int? top)
    {
        Definition = definition;
        DataItems = dataItems;
        Columns = columns;
        FilterFields = filterFields;
        Having = having;
        Order = order;
        Top = top;
    }

    /// <summary>The <c>QueryDefinition&lt;TRow&gt;</c> class.</summary>
    public Type Definition { get; }
    public IReadOnlyList<QueryDataItemMetadata> DataItems { get; }
    public IReadOnlyList<QueryColumnMetadata> Columns { get; }
    public IReadOnlyList<QueryFilterFieldMetadata> FilterFields { get; }
    public IReadOnlyList<QueryFieldFilter> Having { get; }
    public IReadOnlyList<(FieldMetadata Column, bool Descending)> Order { get; }
    public int? Top { get; }

    /// <summary>Whether any column is a total: then the <c>Group</c> columns group (<c>GROUP BY</c>).</summary>
    public bool IsGrouped => Columns.Any(c => c.Method != Queries.QueryColumnMethod.Group);

    /// <summary>The distinct tables it reads: reading the query requires reading each of them.</summary>
    public IEnumerable<TableMetadata> Sources => DataItems.Select(d => d.Table).Distinct();

    /// <summary>The column for a row field, or null if the field is not a column (a filter field).</summary>
    public QueryColumnMetadata? Column(FieldMetadata field) => Columns.FirstOrDefault(c => c.Field == field);
}

/// <summary>A data item: its table, which item it hangs from and how, the join pairs (own field, parent field) and its fixed filters.</summary>
public sealed record QueryDataItemMetadata(int Index, TableMetadata Table, int? Parent, Queries.QueryJoin Join,
    IReadOnlyList<(FieldMetadata Field, FieldMetadata ParentField)> Links, IReadOnlyList<QueryFieldFilter> Filters)
{
    /// <summary>
    /// Whether its rows may be missing: a <c>Left</c> join or hanging from an item that may be missing (its columns are nullable).
    /// </summary>
    public bool Optional { get; init; }
}

/// <summary>A filter in filter syntax on a field.</summary>
public sealed record QueryFieldFilter(FieldMetadata Field, string Filter);

/// <summary>A column: the row field, what it computes, from which data item and field, and the date part.</summary>
public sealed record QueryColumnMetadata(FieldMetadata Field, Queries.QueryColumnMethod Method, int? DataItem, FieldMetadata? Source, Queries.DatePart? Part);

/// <summary>A row filter field (with no value of its own) and the data item field it filters before grouping.</summary>
public sealed record QueryFilterFieldMetadata(FieldMetadata Field, int DataItem, FieldMetadata Source);
