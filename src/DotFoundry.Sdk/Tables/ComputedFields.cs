using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Pages;

namespace DotFoundry.Tables;

/// <summary>
/// Computed field: a <c>{ get; private set; }</c> property of the table whose value is computed, without a database
/// column. How it is computed is stated by the static method of <see cref="IComputedFields{TEntity}"/> on the same table:
/// with an expression translated to SQL (<see cref="ComputedField{TEntity, TValue}.Sql"/>, which can be sorted and
/// filtered by), as an aggregate over another table (a FlowField: <c>Sum</c>, <c>Count</c>, <c>Exist</c>, <c>Lookup</c>,
/// <c>Min</c>, <c>Max</c>, <c>Average</c>; also in SQL, with drill-down) or with code that runs in memory after the rows
/// are read (<c>Value</c>, <c>ValueAsync</c>, <c>Batch</c>; not sortable or filterable). Without
/// <see cref="FieldAttribute"/>, its name is the property's in snake_case.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class ComputedAttribute : Attribute;

/// <summary>
/// The table declares how its <see cref="ComputedAttribute"/> fields are computed:
/// <c>c.Field(x =&gt; x.Total).Sql(x =&gt; x.Quantity * x.UnitPrice)</c>,
/// <c>c.Field(x =&gt; x.Balance).Sum&lt;SalesInvoice&gt;(i =&gt; i.Amount, (x, i) =&gt; i.CustomerNo == x.No)</c>. Each computed
/// field has exactly one definition. <typeparamref name="TEntity"/> is the table itself; a table extension can declare
/// FlowFields only.
/// </summary>
public interface IComputedFields<TEntity> where TEntity : TableEntity
{
    static abstract void Computed(ComputedBuilder<TEntity> computed);
}

/// <summary>How a computed field is computed.</summary>
public enum ComputedKind
{
    /// <summary>Not defined yet (missing <c>Sql</c>, <c>Value</c>, <c>ValueAsync</c> or <c>Batch</c>).</summary>
    None,
    /// <summary>An expression the platform translates to SQL: it goes in the same query as the row and can be sorted and filtered by.</summary>
    Sql,
    /// <summary>Synchronous code over the row, in memory.</summary>
    Value,
    /// <summary>Asynchronous code per row, with data access (<see cref="RecordContext"/>), in memory.</summary>
    ValueAsync,
    /// <summary>Asynchronous code for the whole range read at once (one query for all rows), in memory.</summary>
    Batch,
    /// <summary>A FlowField: an aggregate over another table, in the same query as the row; sortable, filterable and with drill-down.</summary>
    Flow,
}

/// <summary>The definitions of a table's computed fields (<see cref="IComputedFields{TEntity}.Computed"/>).</summary>
public sealed class ComputedBuilder<TEntity> where TEntity : TableEntity
{
    internal List<ComputedDefinition> Definitions { get; } = [];

    /// <summary>The computed field defined next: a property of the table, <c>x =&gt; x.Field</c>.</summary>
    public ComputedField<TEntity, TValue> Field<TValue>(Expression<Func<TEntity, TValue>> field)
    {
        ArgumentNullException.ThrowIfNull(field);
        var body = field.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : field.Body;
        if (body is not MemberExpression { Member: PropertyInfo property } member || member.Expression != field.Parameters[0])
            throw new ArgumentException($"Computed fields are declared with a property of the table: x => x.Field, not '{field}'.", nameof(field));
        var definition = new ComputedDefinition(property);
        Definitions.Add(definition);
        return new ComputedField<TEntity, TValue>(definition);
    }
}

/// <summary>
/// How a computed field is computed: exactly one of <c>Sql</c>, a FlowField aggregate, <c>Value</c>, <c>ValueAsync</c> or
/// <c>Batch</c>.
/// </summary>
public sealed class ComputedField<TEntity, TValue> where TEntity : TableEntity
{
    private readonly ComputedDefinition _definition;

    internal ComputedField(ComputedDefinition definition) => _definition = definition;

    /// <summary>
    /// An expression over the row translated to SQL: it can use its columns, its FlowFields and other <c>Sql</c> computed
    /// fields. It is computed in the same query that fetches the row, and the field can be sorted and filtered by, also
    /// from code (<c>Where(x =&gt; x.Field &gt; 0)</c>).
    /// </summary>
    public void Sql(Expression<Func<TEntity, TValue>> expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        _definition.Define(ComputedKind.Sql, expression);
    }

    /// <summary>
    /// FlowField: the sum of <paramref name="field"/> over the rows of <typeparamref name="TSource"/> that meet
    /// <paramref name="where"/>, in the same query as the row (sortable, filterable, and clicking it opens those rows).
    /// The field has the source field's type.
    /// </summary>
    /// <param name="field">The source field: <c>i =&gt; i.Amount</c>.</param>
    /// <param name="where">
    /// Which source rows count, <c>(x, i) =&gt; i.CustomerNo == x.No &amp;&amp; !i.Paid</c>: comparisons of a source field with
    /// a field of the row (<c>==</c>) or a constant, combined with <c>&amp;&amp;</c>; <c>new[] { … }.Contains(i.Field)</c>;
    /// a FlowFilter field with <see cref="FlowFilters.Matches{T}(T, T)"/>; a relative date with
    /// <see cref="FlowFilters.MatchesFilter{T}(T, string)"/>. In a table extension, <c>x.Base()</c> gives the fields of the
    /// extended row.
    /// </param>
    public void Sum<TSource>(Expression<Func<TSource, TValue>> field, Expression<Func<TEntity, TSource, bool>>? where = null) where TSource : TableEntity
        => Flow(FlowMethod.Sum, typeof(TSource), field, where);

    /// <summary>FlowField: how many rows of <typeparamref name="TSource"/> meet <paramref name="where"/> (all of them without it). The field is <c>int</c>.</summary>
    public void Count<TSource>(Expression<Func<TEntity, TSource, bool>>? where = null) where TSource : TableEntity
        => Flow(FlowMethod.Count, typeof(TSource), null, where);

    /// <summary>FlowField: whether any row of <typeparamref name="TSource"/> meets <paramref name="where"/>. The field is <c>bool</c>.</summary>
    public void Exist<TSource>(Expression<Func<TEntity, TSource, bool>>? where = null) where TSource : TableEntity
        => Flow(FlowMethod.Exist, typeof(TSource), null, where);

    /// <summary>FlowField: <paramref name="field"/> of the first row (by primary key) that meets <paramref name="where"/>, or null. The field is nullable.</summary>
    public void Lookup<TSource>(Expression<Func<TSource, TValue>> field, Expression<Func<TEntity, TSource, bool>>? where = null) where TSource : TableEntity
        => Flow(FlowMethod.Lookup, typeof(TSource), field, where);

    /// <summary>FlowField: the minimum of <paramref name="field"/>, or null without rows. The field is nullable.</summary>
    public void Min<TSource>(Expression<Func<TSource, TValue>> field, Expression<Func<TEntity, TSource, bool>>? where = null) where TSource : TableEntity
        => Flow(FlowMethod.Min, typeof(TSource), field, where);

    /// <summary>FlowField: the maximum of <paramref name="field"/>, or null without rows. The field is nullable.</summary>
    public void Max<TSource>(Expression<Func<TSource, TValue>> field, Expression<Func<TEntity, TSource, bool>>? where = null) where TSource : TableEntity
        => Flow(FlowMethod.Max, typeof(TSource), field, where);

    /// <summary>FlowField: the average of <paramref name="field"/>, or null without rows. The field is nullable (<c>double?</c> for integers).</summary>
    public void Average<TSource>(Expression<Func<TSource, TValue>> field, Expression<Func<TEntity, TSource, bool>>? where = null) where TSource : TableEntity
        => Flow(FlowMethod.Average, typeof(TSource), field, where);

    private void Flow(FlowMethod method, Type source, LambdaExpression? field, LambdaExpression? where)
    {
        if (method is not (FlowMethod.Count or FlowMethod.Exist)) ArgumentNullException.ThrowIfNull(field);
        _definition.Define(ComputedKind.Flow, flow: new FlowDefinition(method, source, field, where));
    }

    /// <summary>Code over the row already read, without data access. The field cannot be sorted or filtered by.</summary>
    public void Value(Func<TEntity, TValue> compute)
    {
        ArgumentNullException.ThrowIfNull(compute);
        _definition.Define(ComputedKind.Value, value: row => compute((TEntity)row));
    }

    /// <summary>
    /// Asynchronous code per row, with access to data and the user (<see cref="RecordContext"/>); changes are not saved.
    /// It makes one call per row: for many rows, prefer <see cref="Batch"/>. The field cannot be sorted or filtered by.
    /// </summary>
    public void ValueAsync(Func<TEntity, RecordContext, Task<TValue>> compute)
    {
        ArgumentNullException.ThrowIfNull(compute);
        _definition.Define(ComputedKind.ValueAsync, valueAsync: async (row, context) => await compute((TEntity)row, context));
    }

    /// <summary>
    /// Asynchronous code that receives all rows read (a range of the list, the card's row) and returns each one's value;
    /// a row missing from the dictionary keeps the default value. The field cannot be sorted or filtered by.
    /// </summary>
    public void Batch(Func<IReadOnlyList<TEntity>, RecordContext, Task<IReadOnlyDictionary<TEntity, TValue>>> compute)
    {
        ArgumentNullException.ThrowIfNull(compute);
        _definition.Define(ComputedKind.Batch, batch: async (rows, context) =>
        {
            var values = await compute([.. rows.Cast<TEntity>()], context);
            var result = new Dictionary<TableEntity, object?>(ReferenceEqualityComparer.Instance);
            foreach (var (row, value) in values) result[row] = value;
            return result;
        });
    }
}

/// <summary>An untyped definition, as read by the metadata compiler.</summary>
internal sealed class ComputedDefinition(PropertyInfo property)
{
    public PropertyInfo Property { get; } = property;
    public ComputedKind Kind { get; private set; }

    /// <summary>How many times it was defined (more than once is an error, <c>DF0151</c>).</summary>
    public int Definitions { get; private set; }

    public LambdaExpression? Sql { get; private set; }
    public Func<TableEntity, object?>? Value { get; private set; }
    public Func<TableEntity, RecordContext, Task<object?>>? ValueAsync { get; private set; }
    public Func<IReadOnlyList<TableEntity>, RecordContext, Task<IReadOnlyDictionary<TableEntity, object?>>>? Batch { get; private set; }
    public FlowDefinition? Flow { get; private set; }

    public void Define(ComputedKind kind, LambdaExpression? sql = null, Func<TableEntity, object?>? value = null,
        Func<TableEntity, RecordContext, Task<object?>>? valueAsync = null,
        Func<IReadOnlyList<TableEntity>, RecordContext, Task<IReadOnlyDictionary<TableEntity, object?>>>? batch = null,
        FlowDefinition? flow = null)
    {
        Flow = flow;
        Definitions++;
        Kind = kind;
        Sql = sql;
        Value = value;
        ValueAsync = valueAsync;
        Batch = batch;
    }
}

/// <summary>A FlowField as declared: the aggregate, the source table, its field and the condition (row, source).</summary>
internal sealed record FlowDefinition(FlowMethod Method, Type Source, LambdaExpression? Field, LambdaExpression? Where);
