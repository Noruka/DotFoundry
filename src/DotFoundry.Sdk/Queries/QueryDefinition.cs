using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Queries;

/// <summary>
/// La fila de una consulta (03/12/2026): una propiedad pública con <c>get; set;</c> por columna, sin <c>[Field]</c> (el nombre
/// es el de la propiedad en snake_case) y sin columnas en PostgreSQL. Hereda de <see cref="TableEntity"/> para que la lean
/// como una tabla de solo lectura una <c>ListPage</c>, los widgets, una <c>ApiPage</c> y <see cref="IDataContext.Query{TEntity}()"/>.
/// <see cref="TableEntity.SystemId"/> lo calcula la plataforma con los valores de las columnas agrupadas; no se guarda nada.
/// </summary>
public abstract class QueryRow : TableEntity
{
}

/// <summary>
/// Una consulta declarativa (03/12/2026): las tablas que lee, cómo se unen, qué columnas agrupa o suma y con qué filtros.
/// La plataforma la traduce a una sola consulta SQL. Lleva <see cref="QueryAttribute"/> con su nombre.
/// </summary>
public abstract class QueryDefinition
{
    internal QueryDefinition() { }

    /// <summary>El tipo de la fila (<see cref="QueryRow"/>).</summary>
    public abstract Type RowType { get; }

    /// <summary>Ejecuta la declaración y devuelve lo declarado.</summary>
    public abstract QueryLayout Describe();
}

/// <inheritdoc cref="QueryDefinition"/>
public abstract class QueryDefinition<TRow> : QueryDefinition where TRow : QueryRow
{
    public sealed override Type RowType => typeof(TRow);

    /// <summary>Declara la consulta: <c>q.From&lt;T&gt;()</c>, uniones, columnas, filtros y orden.</summary>
    protected abstract void Build(QueryBuilder<TRow> q);

    public sealed override QueryLayout Describe()
    {
        var builder = new QueryBuilder<TRow>();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>El nombre de la consulta (snake_case, único en la extensión como el de una tabla) en su <see cref="QueryDefinition{TRow}"/>.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class QueryAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>Cómo se une un elemento de datos al anterior.</summary>
public enum QueryJoin
{
    /// <summary>Solo las filas con pareja en los dos lados.</summary>
    Inner,
    /// <summary>Todas las filas del anterior, con o sin pareja (las columnas de este, vacías si no hay).</summary>
    Left,
    /// <summary>Cada fila del anterior con cada fila de este, sin condición.</summary>
    Cross,
}

/// <summary>La parte de una fecha por la que agrupa una columna.</summary>
public enum DatePart
{
    Year,
    /// <summary>El número del mes (1 a 12).</summary>
    Month,
    /// <summary>El día del mes (1 a 31).</summary>
    Day,
}

/// <summary>Qué calcula una columna de consulta.</summary>
public enum QueryColumnMethod
{
    /// <summary>El valor tal cual; si la consulta tiene algún total, agrupa por él.</summary>
    Group,
    Sum,
    Average,
    Min,
    Max,
    /// <summary>Cuántas filas (o cuántas con pareja en un elemento de datos).</summary>
    Count,
}

/// <summary>Los filtros de una consulta que se ponen al leerla desde el código (<see cref="IDataContext.Query{TRow}(Action{QueryFilters{TRow}})"/>).</summary>
public sealed class QueryFilters<TRow> where TRow : QueryRow
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    /// <summary>Lo puesto, por nombre de propiedad.</summary>
    public IReadOnlyDictionary<string, string> Values => _values;

    /// <summary>
    /// Pone un filtro con la sintaxis de filtros (<c>"-CY..CY"</c>, <c>"C0001|C0002"</c>) en un campo de filtro
    /// (<see cref="QueryBuilder{TRow}.FilterField{T, TValue}"/>, se aplica antes de agrupar) o en una columna (después).
    /// </summary>
    public QueryFilters<TRow> Set<TValue>(Expression<Func<TRow, TValue>> field, string filter)
    {
        _values[QueryExpressionHelper.Property(field).Name] = filter;
        return this;
    }
}

internal static class QueryExpressionHelper
{
    public static PropertyInfo Property<TEntity, TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var body = selector.Body is UnaryExpression { NodeType: ExpressionType.Convert } unary ? unary.Operand : selector.Body;
        if (body is MemberExpression { Member: PropertyInfo property } member && member.Expression == selector.Parameters[0])
            return property;
        throw new ArgumentException($"'{selector}' must select a property of {typeof(TEntity).Name} (x => x.Field).", nameof(selector));
    }
}
