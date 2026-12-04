using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Pages;

namespace DotFoundry.Tables;

/// <summary>
/// Computed field: a <c>{ get; private set; }</c> property of the table whose value is computed, without a database
/// column. How it is computed is stated by the static method of <see cref="IComputedFields{TEntity}"/> on the same table:
/// with an expression translated to SQL (<see cref="ComputedField{TEntity, TValue}.Sql"/>, which can be sorted and
/// filtered by) or with code that runs in memory after the rows are read (<c>Value</c>, <c>ValueAsync</c>,
/// <c>Batch</c>; not sortable or filterable). Without <see cref="FieldAttribute"/>, its name is the property's in
/// snake_case.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class ComputedAttribute : Attribute;

/// <summary>
/// The table declares how its <see cref="ComputedAttribute"/> fields are computed:
/// <c>c.Field(x =&gt; x.Total).Sql(x =&gt; x.Quantity * x.UnitPrice)</c>. Each computed field has exactly one definition.
/// <typeparamref name="TEntity"/> is the table itself.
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

/// <summary>How a computed field is computed: one of the four ways, exactly one.</summary>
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

    public void Define(ComputedKind kind, LambdaExpression? sql = null, Func<TableEntity, object?>? value = null,
        Func<TableEntity, RecordContext, Task<object?>>? valueAsync = null,
        Func<IReadOnlyList<TableEntity>, RecordContext, Task<IReadOnlyDictionary<TableEntity, object?>>>? batch = null)
    {
        Definitions++;
        Kind = kind;
        Sql = sql;
        Value = value;
        ValueAsync = valueAsync;
        Batch = batch;
    }
}
