using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Reports;

/// <summary>
/// A report's dataset: the top-level data items (<see cref="Item{T}"/>), each with its children. Each table appears only
/// once in the dataset, so layouts refer to it by its type (<c>DF0251</c>).
/// </summary>
public sealed class DatasetBuilder<TOptions> where TOptions : class
{
    private readonly List<IDataItemBuilder> _items = [];

    internal DatasetBuilder() { }

    /// <summary>A top-level data item: all rows of the table that match its filters, with no link.</summary>
    public DataItemBuilder<TOptions, T> Item<T>() where T : TableEntity
    {
        var item = new DataItemBuilder<TOptions, T>(null);
        _items.Add(item);
        return item;
    }

    internal IReadOnlyList<DataItemLayout> ToLayout() => [.. _items.Select(i => i.ToLayout())];
}

internal interface IDataItemBuilder
{
    DataItemLayout ToLayout();
}

/// <summary>
/// A dataset data item over the table <typeparamref name="T"/>. Each method returns the same item for chaining;
/// <see cref="Item{TChild}"/> returns the child item.
/// </summary>
public sealed class DataItemBuilder<TOptions, T> : IDataItemBuilder where TOptions : class where T : TableEntity
{
    private readonly LambdaExpression? _link;
    private readonly List<LambdaExpression> _where = [];
    private readonly List<LambdaExpression> _requestFilters = [];
    private readonly List<(LambdaExpression Field, bool Descending)> _orderBy = [];
    private readonly List<LambdaExpression> _columns = [];
    private readonly List<ReportComputeLayout> _computed = [];
    private readonly List<IDataItemBuilder> _children = [];
    private int? _take;
    private string? _caption;
    private bool _printOnlyIfDetail;

    internal DataItemBuilder(LambdaExpression? link) => _link = link;

    /// <summary>Fixed filter in LINQ; translated to SQL.</summary>
    public DataItemBuilder<TOptions, T> Where(Expression<Func<T, bool>> condition) { _where.Add(condition); return this; }

    /// <summary>Filter that depends on the request options (<c>(o, e) =&gt; e.PostingDate &gt;= o.From</c>); translated to SQL.</summary>
    public DataItemBuilder<TOptions, T> Where(Expression<Func<TOptions, T, bool>> condition) { _where.Add(condition); return this; }

    /// <summary>
    /// Fields the user can filter on the request page in filter syntax: they appear on the data item's filter tab and in
    /// the address (<c>?Customer.No=C0001</c>).
    /// </summary>
    public DataItemBuilder<TOptions, T> RequestFilters(params Expression<Func<T, object?>>[] fields) { _requestFilters.AddRange(fields); return this; }

    /// <summary>Order of the data item's rows; can be called several times (the first one takes precedence). Without it, by primary key.</summary>
    public DataItemBuilder<TOptions, T> OrderBy(Expression<Func<T, object?>> field, bool descending = false) { _orderBy.Add((field, descending)); return this; }

    /// <summary>At most this many rows of the data item (per parent row in a child item).</summary>
    public DataItemBuilder<TOptions, T> Take(int rows) { _take = rows; return this; }

    /// <summary>Caption of the data item in the default layouts (the title of its table or sheet); by default, the table's.</summary>
    public DataItemBuilder<TOptions, T> Caption(string caption) { _caption = caption; return this; }

    /// <summary>
    /// The data item's columns in the default layouts and in "all columns" of a custom layout, in that order. If not
    /// declared: the table's fields that are not system, file or obsolete fields, followed by the computed ones.
    /// </summary>
    public DataItemBuilder<TOptions, T> Columns(params Expression<Func<T, object?>>[] fields) { _columns.AddRange(fields); return this; }

    /// <summary>
    /// A parent row is printed only if it has rows in this data item (declared on the child, which is what decides it).
    /// </summary>
    public DataItemBuilder<TOptions, T> RequiredByParent(bool required = true) { _printOnlyIfDetail = required; return this; }

    /// <summary>
    /// A column computed in C# for each row: its type is the function's return type, and it is rendered and exported as
    /// such (an <c>int</c> becomes a number in Excel). Layouts refer to it by <paramref name="name"/>, which is also its
    /// caption.
    /// </summary>
    public DataItemBuilder<TOptions, T> Compute<TValue>(string name, Func<T, TValue> value)
    {
        _computed.Add(new ReportComputeLayout(name, typeof(TValue), (_, row) => value((T)row), null));
        return this;
    }

    /// <summary>Like <see cref="Compute{TValue}(string, Func{T, TValue})"/>, with the request options.</summary>
    public DataItemBuilder<TOptions, T> Compute<TValue>(string name, Func<TOptions, T, TValue> value)
    {
        _computed.Add(new ReportComputeLayout(name, typeof(TValue), (scope, row) => value((TOptions)scope.OptionsObject, (T)row), null));
        return this;
    }

    /// <summary>
    /// A computed column that needs data (<see cref="ReportScope.Data"/>, the parent row, who runs it). Its type is that
    /// of the returned <c>Task</c>. It is computed row by row: for many rows, prefer a FlowField or a child data item.
    /// </summary>
    public DataItemBuilder<TOptions, T> ComputeAsync<TValue>(string name, Func<ReportScope<TOptions>, T, Task<TValue>> value)
    {
        _computed.Add(new ReportComputeLayout(name, typeof(TValue), null, async (scope, row) => await value((ReportScope<TOptions>)scope, (T)row)));
        return this;
    }

    /// <summary>
    /// A child data item, linked to this one by field equalities (<c>(c, e) =&gt; e.CustomerNo == c.No</c>): for each row
    /// of this item, the child rows that match the link. The engine reads them in batches, one query per batch of parent
    /// rows.
    /// </summary>
    public DataItemBuilder<TOptions, TChild> Item<TChild>(Expression<Func<T, TChild, bool>> link) where TChild : TableEntity
    {
        var child = new DataItemBuilder<TOptions, TChild>(link);
        _children.Add(child);
        return child;
    }

    DataItemLayout IDataItemBuilder.ToLayout() => new(
        typeof(T), _caption, _link, _where, _requestFilters, _orderBy, _take, _columns, _computed, [.. _children.Select(c => c.ToLayout())], _printOnlyIfDetail);
}

/// <summary>
/// A dataset data item as declared. The expressions are analyzed by the metadata compiler (<c>DF0251</c>,
/// <c>DF0254</c>) and translated to SQL by the engine.
/// </summary>
public sealed record DataItemLayout(
    Type EntityType,
    string? CaptionKey,
    LambdaExpression? Link,
    IReadOnlyList<LambdaExpression> Where,
    IReadOnlyList<LambdaExpression> RequestFilters,
    IReadOnlyList<(LambdaExpression Field, bool Descending)> OrderBy,
    int? Take,
    IReadOnlyList<LambdaExpression> Columns,
    IReadOnlyList<ReportComputeLayout> Computed,
    IReadOnlyList<DataItemLayout> Children,
    bool RequiredByParent);

/// <summary>
/// A computed column: its name (and caption), its return type and the function, synchronous or asynchronous. The
/// functions receive the report scope and the row.
/// </summary>
public sealed record ReportComputeLayout(string Name, Type ValueType, Func<ReportScope, object, object?>? Value, Func<ReportScope, object, Task<object?>>? ValueAsync);

/// <summary>A layout column: a field of a dataset table or a computed column of its data item (by name).</summary>
public sealed record ReportColumnRef(Type EntityType, PropertyInfo? Property, string? Computed)
{
    public static ReportColumnRef Of(Type entityType, LambdaExpression field) => new(entityType, ReportExpressions.Property(field, entityType), null);

    public static ReportColumnRef Named(Type entityType, string computed) => new(entityType, null, computed);

    public override string ToString() => Property?.Name ?? Computed ?? "?";
}
