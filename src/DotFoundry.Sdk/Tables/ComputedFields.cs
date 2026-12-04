using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Pages;

namespace DotFoundry.Tables;

/// <summary>
/// Campo computed (03/12/2026, punto 2.1 del repaso): una propiedad <c>{ get; private set; }</c> de la tabla cuyo valor se
/// calcula, sin columna en la base de datos. Cómo se calcula lo dice el método estático de <see cref="IComputedFields{TEntity}"/>
/// de la misma tabla: con una expresión que se traduce a SQL (<see cref="ComputedField{TEntity, TValue}.Sql"/>, se puede
/// ordenar y filtrar por él) o con código que corre en memoria después de leer las filas (<c>Value</c>, <c>ValueAsync</c>,
/// <c>Batch</c>; ni se ordena ni se filtra por él). Sin <see cref="FieldAttribute"/>, su nombre es el de la propiedad en snake_case.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class ComputedAttribute : Attribute;

/// <summary>
/// La tabla declara cómo se calculan sus campos <see cref="ComputedAttribute"/>, como las propiedades computed de un
/// componente: <c>c.Field(x =&gt; x.Total).Sql(x =&gt; x.Quantity * x.UnitPrice)</c>. Cada campo computed tiene exactamente una
/// definición. <typeparamref name="TEntity"/> es la propia tabla.
/// </summary>
public interface IComputedFields<TEntity> where TEntity : TableEntity
{
    static abstract void Computed(ComputedBuilder<TEntity> computed);
}

/// <summary>Cómo se calcula un campo computed.</summary>
public enum ComputedKind
{
    /// <summary>Todavía sin definición (falta <c>Sql</c>, <c>Value</c>, <c>ValueAsync</c> o <c>Batch</c>).</summary>
    None,
    /// <summary>Una expresión que la plataforma traduce a SQL: va en la misma consulta que la fila y se ordena y filtra por ella.</summary>
    Sql,
    /// <summary>Código síncrono sobre la fila, en memoria.</summary>
    Value,
    /// <summary>Código asíncrono por fila, con acceso a datos (<see cref="RecordContext"/>), en memoria.</summary>
    ValueAsync,
    /// <summary>Código asíncrono para todo el tramo leído de una vez (una consulta para todas las filas), en memoria.</summary>
    Batch,
}

/// <summary>Las definiciones de los campos computed de una tabla (<see cref="IComputedFields{TEntity}.Computed"/>).</summary>
public sealed class ComputedBuilder<TEntity> where TEntity : TableEntity
{
    internal List<ComputedDefinition> Definitions { get; } = [];

    /// <summary>El campo computed que se define a continuación: una propiedad de la tabla, <c>x =&gt; x.Campo</c>.</summary>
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

/// <summary>Cómo se calcula un campo computed: una de las cuatro formas, solo una.</summary>
public sealed class ComputedField<TEntity, TValue> where TEntity : TableEntity
{
    private readonly ComputedDefinition _definition;

    internal ComputedField(ComputedDefinition definition) => _definition = definition;

    /// <summary>
    /// Una expresión sobre la fila que se traduce a SQL: puede usar sus columnas, sus FlowFields y otros campos computed
    /// <c>Sql</c>. Se calcula en la misma consulta que trae la fila y se puede ordenar y filtrar por el campo, también desde
    /// el código (<c>Where(x =&gt; x.Campo &gt; 0)</c>).
    /// </summary>
    public void Sql(Expression<Func<TEntity, TValue>> expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        _definition.Define(ComputedKind.Sql, expression);
    }

    /// <summary>Código sobre la fila ya leída, sin acceso a datos. No se ordena ni se filtra por el campo.</summary>
    public void Value(Func<TEntity, TValue> compute)
    {
        ArgumentNullException.ThrowIfNull(compute);
        _definition.Define(ComputedKind.Value, value: row => compute((TEntity)row));
    }

    /// <summary>
    /// Código asíncrono por fila, con acceso a datos y al usuario (<see cref="RecordContext"/>); lo que cambie no se guarda.
    /// Hace una llamada por fila: para muchas filas, mejor <see cref="Batch"/>. No se ordena ni se filtra por el campo.
    /// </summary>
    public void ValueAsync(Func<TEntity, RecordContext, Task<TValue>> compute)
    {
        ArgumentNullException.ThrowIfNull(compute);
        _definition.Define(ComputedKind.ValueAsync, valueAsync: async (row, context) => await compute((TEntity)row, context));
    }

    /// <summary>
    /// Código asíncrono que recibe todas las filas leídas (un tramo de la lista, la fila de la ficha) y devuelve el valor de
    /// cada una; una fila que falte en el diccionario se queda con el valor por defecto. No se ordena ni se filtra por el campo.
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

/// <summary>Una definición sin tipos, la que lee el compilador de metadatos.</summary>
internal sealed class ComputedDefinition(PropertyInfo property)
{
    public PropertyInfo Property { get; } = property;
    public ComputedKind Kind { get; private set; }

    /// <summary>Cuántas veces se definió (más de una es un error, <c>DF0151</c>).</summary>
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
