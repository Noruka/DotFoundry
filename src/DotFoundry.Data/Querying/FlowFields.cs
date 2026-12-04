using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Data.Querying;

/// <summary>
/// Los campos calculados (<see cref="FlowFieldAttribute"/>) como expresiones de LINQ: una subconsulta sobre la tabla origen,
/// correlacionada con la fila, que EF Core traduce a un subselect. La lista y la ficha las proyectan en la misma consulta que
/// trae las filas (una consulta, sin una por fila) y <see cref="TableQuery"/> las usa para ordenar y filtrar por ellas.
/// La tabla origen se obtiene de <c>sources</c>: el <c>IQueryable</c> raíz de esa tabla en el mismo contexto.
/// </summary>
public static class FlowFields
{
    /// <summary>
    /// Los filtros del drill-down de un campo calculado (03/12/2026): los de su cálculo, sobre la tabla origen, para abrir la
    /// lista con lo que se ha sumado o contado. <c>Field</c> lleva el valor de ese campo en la fila; <c>Const</c>, la constante;
    /// <c>Filter</c>, su texto con la sintaxis de filtros; un campo FlowFilter, lo que tenga en <paramref name="scope"/>
    /// («Filter totals by»), o nada si está vacío (igual que el total). Null si el campo no es de los que suman, cuentan o leen
    /// otra tabla (un computed no tiene drill-down).
    /// </summary>
    public static IReadOnlyList<ListFilter>? DrillDownFilters(FieldMetadata field, TableEntity row, FlowScope? scope = null)
    {
        if (field.Flow is not { } flow)
            return null;
        var filters = new List<ListFilter>();
        foreach (var filter in flow.Filters)
        {
            var key = filter.SourceField.Key;
            if (filter.Filter is { } text)
                filters.Add(ListFilter.Of(key, text));
            else if (filter.Field is { IsFlowFilter: true } flowFilter)
            {
                if (scope?.FilterOf(flowFilter) is { } value)
                    filters.Add(ListFilter.Of(key, value));
            }
            else
            {
                // Sin valor, «vacío»: un filtro de igualdad con null no filtraría y la lista enseñaría de más.
                var value = filter.Field is { } with ? with.GetValue(row) : filter.Constant;
                filters.Add(value is null ? new ListFilter(key, ListOperator.IsEmpty) : new ListFilter(key, ListOperator.Equals, value));
            }
        }
        return filters;
    }

    /// <summary>
    /// La expresión del valor del campo calculado para la fila <paramref name="entity"/> (del tipo de la tabla).
    /// <paramref name="scope"/> da la hora de las fechas relativas y el valor de los campos FlowFilter; sin él, ahora y sin filtros.
    /// </summary>
    public static Expression Build(FieldMetadata field, Expression entity, Func<TableMetadata, IQueryable> sources, FlowScope? scope = null)
    {
        if (field.Computed is { Kind: ComputedKind.Sql, Sql: { } sql })
            return Computed(field, sql, entity, sources, scope);
        var flow = field.Flow ?? throw new ArgumentException($"'{field.Property.Name}' is not a calculated field.", nameof(field));
        var sourceType = flow.Source.ClrType;
        var row = Expression.Parameter(sourceType, "s");
        var now = scope?.Now ?? DateTimeOffset.UtcNow;

        Expression? predicate = null;
        foreach (var filter in flow.Filters)
        {
            // El campo origen puede ser a su vez calculado: su subconsulta va dentro de esta.
            var left = filter.SourceField.IsCalculated
                ? TableQuery.ValueOf(flow.Source, filter.SourceField, row, sources, scope)
                : Expression.Property(row, filter.SourceField.Property);
            Expression condition;
            if (filter.Filter is { } text)
                condition = TableQuery.Condition(left, filter.SourceField.ClrType, ListFilter.Of(filter.SourceField.Key, text), now, values: filter.SourceField.Enum);
            else if (filter.Field is { IsFlowFilter: true } flowFilter)
            {
                // Un campo FlowFilter vacío no filtra («Filter totals by» sin poner).
                if (scope?.FilterOf(flowFilter) is not { } value)
                    continue;
                condition = TableQuery.Condition(left, filter.SourceField.ClrType, ListFilter.Of(flowFilter.Key, value), now, values: filter.SourceField.Enum);
            }
            else
            {
                Expression right = filter.Field is { } with
                    ? Value(with, entity, sources, scope)
                    : TableQuery.Parameter(filter.Constant, filter.SourceField.ClrType);
                (left, right) = Align(left, right);
                condition = Expression.Equal(left, right);
            }
            predicate = predicate is null ? condition : Expression.AndAlso(predicate, condition);
        }

        Expression source = sources(flow.Source).Expression;
        if (predicate is not null)
            source = Expression.Call(Where.MakeGenericMethod(sourceType), source, Expression.Quote(Expression.Lambda(predicate, row)));

        switch (flow.Method)
        {
            case FlowMethod.Count:
                return Expression.Call(Count.MakeGenericMethod(sourceType), source);
            case FlowMethod.Exist:
                return Expression.Call(Any.MakeGenericMethod(sourceType), source);
            case FlowMethod.Sum:
            {
                var selector = Expression.Lambda(TableQuery.ValueOf(flow.Source, flow.SourceField!, row, sources, scope), row);
                var sum = Expression.Call(Aggregate(nameof(Queryable.Sum), flow.SourceField!.ClrType).MakeGenericMethod(sourceType), source, Expression.Quote(selector));
                // La suma de una columna anulable es anulable; sin filas vale 0.
                return sum.Type != field.ClrType ? Expression.Coalesce(sum, Expression.Default(field.ClrType)) : sum;
            }
            case FlowMethod.Average:
            {
                var selector = Expression.Lambda(AsNullable(TableQuery.ValueOf(flow.Source, flow.SourceField!, row, sources, scope)), row);
                return Expression.Call(Aggregate(nameof(Queryable.Average), selector.ReturnType).MakeGenericMethod(sourceType), source, Expression.Quote(selector));
            }
            case FlowMethod.Min:
            case FlowMethod.Max:
            {
                var selector = Expression.Lambda(AsNullable(TableQuery.ValueOf(flow.Source, flow.SourceField!, row, sources, scope)), row);
                var method = (flow.Method == FlowMethod.Min ? MinOf : MaxOf).MakeGenericMethod(sourceType, selector.ReturnType);
                return Expression.Call(method, source, Expression.Quote(selector));
            }
            case FlowMethod.Lookup:
            {
                // La primera fila por clave primaria, como el Lookup de un FlowField.
                var first = true;
                foreach (var key in flow.Source.PrimaryKey)
                {
                    var keySelector = Expression.Lambda(Expression.Property(row, key.Property), row);
                    var order = (first ? OrderBy : ThenBy).MakeGenericMethod(sourceType, key.ClrType);
                    source = Expression.Call(order, source, Expression.Quote(keySelector));
                    first = false;
                }
                var selector = Expression.Lambda(AsNullable(TableQuery.ValueOf(flow.Source, flow.SourceField!, row, sources, scope)), row);
                var projected = Expression.Call(Select.MakeGenericMethod(sourceType, selector.ReturnType), source, Expression.Quote(selector));
                return Expression.Call(FirstOrDefault.MakeGenericMethod(selector.ReturnType), projected);
            }
            default:
                throw new NotSupportedException($"Flow method {flow.Method} is not supported.");
        }
    }

    /// <summary>
    /// Un computed <c>Sql</c> (03/12/2026): el cuerpo de su expresión sobre la fila <paramref name="entity"/>, con cada FlowField
    /// o computed que use cambiado por su propia expresión, para que todo quede en la misma consulta.
    /// </summary>
    private static Expression Computed(FieldMetadata field, LambdaExpression sql, Expression entity, Func<TableMetadata, IQueryable> sources, FlowScope? scope)
        => new RowFields(field.Owner, sql.Parameters[0], entity, sources, scope).Visit(sql.Body);

    /// <summary>Cambia <c>x.Campo</c> de la expresión por el valor del campo en la fila de la consulta.</summary>
    private sealed class RowFields(TableMetadata table, ParameterExpression row, Expression entity, Func<TableMetadata, IQueryable> sources, FlowScope? scope) : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression != row || node.Member is not PropertyInfo property)
                return base.VisitMember(node);
            var field = table.Fields.FirstOrDefault(f => f.Property.Name == property.Name);
            return field is not null ? TableQuery.ValueOf(table, field, entity, sources, scope) : Expression.Property(entity, property);
        }

        protected override Expression VisitParameter(ParameterExpression node) => node == row ? entity : node;
    }

    /// <summary>
    /// El valor de un campo de la fila con el que se compara la tabla origen. Un calculado de una extensión de tabla se
    /// calcula sobre la fila extendida, así que el campo puede ser de esa fila o de su compañera (proyectada por SystemId).
    /// </summary>
    private static Expression Value(FieldMetadata field, Expression entity, Func<TableMetadata, IQueryable> sources, FlowScope? scope)
    {
        if (field.Property.DeclaringType!.IsAssignableFrom(entity.Type))
            return Expression.Property(entity, field.Property);
        if (field.IsExtensionField)
            return TableQuery.ValueOf(field.Owner.Extends!, field, entity, sources, scope);
        throw new ListQueryException($"'{field.Key}' is not a field of {entity.Type.Name}.");
    }

    /// <summary>
    /// Trae las filas con sus campos calculados y sus filas de extensión de tabla en una sola consulta: proyecta la fila,
    /// cada subconsulta y cada compañera, y al volver deja cada valor en su propiedad (que EF Core ignora, así que no se
    /// guarda) y cada compañera junto a su fila (<see cref="TableEntity.AttachExtension"/>).
    /// </summary>
    public static async Task<IReadOnlyList<TableEntity>> LoadAsync(IQueryable source, TableMetadata table, Func<TableMetadata, IQueryable> sources, CancellationToken cancellationToken = default)
        => await LoadAsync(source, table, sources, include: null, includeExtension: null, scope: null, cancellationToken);

    /// <summary>
    /// Como <see cref="LoadAsync(IQueryable, TableMetadata, Func{TableMetadata, IQueryable}, CancellationToken)"/>, pero
    /// calcula solo los campos que <paramref name="include"/> admite y carga solo las extensiones de tabla que
    /// <paramref name="includeExtension"/> admite (los demás se quedan con su valor por defecto): es como el servicio de
    /// tabla deja fuera lo que quien actúa no puede leer. <paramref name="scope"/> resuelve los filtros de los campos
    /// calculados (fechas relativas y campos FlowFilter, <see cref="FlowScope.From"/>).
    /// </summary>
    public static async Task<IReadOnlyList<TableEntity>> LoadAsync(IQueryable source, TableMetadata table, Func<TableMetadata, IQueryable> sources,
        Func<FieldMetadata, bool>? include, Func<TableMetadata, bool>? includeExtension = null, FlowScope? scope = null, CancellationToken cancellationToken = default)
    {
        var extensions = table.Extensions.Where(e => includeExtension is null || includeExtension(e)).ToList();
        var flows = table.FlowFields.Concat(extensions.SelectMany(e => e.FlowFields)).Where(f => include is null || include(f)).ToList();
        if (flows.Count == 0 && extensions.Count == 0)
            return await TableQuery.ToListAsync(source, cancellationToken);

        var entity = Expression.Parameter(table.ClrType, "e");
        var values = flows.Select(f => (Expression)Expression.Convert(TableQuery.ValueOf(table, f, entity, sources, scope), typeof(object)));
        var companions = extensions.Select(e => (Expression)Expression.Convert(ExtensionRow(e, entity, sources), typeof(TableEntity)));
        var init = Expression.MemberInit(
            Expression.New(typeof(FlowRow)),
            Expression.Bind(typeof(FlowRow).GetProperty(nameof(FlowRow.Entity))!, entity),
            Expression.Bind(typeof(FlowRow).GetProperty(nameof(FlowRow.Values))!, Expression.NewArrayInit(typeof(object), values)),
            Expression.Bind(typeof(FlowRow).GetProperty(nameof(FlowRow.Extensions))!, Expression.NewArrayInit(typeof(TableEntity), companions)));
        var projection = Expression.Call(Select.MakeGenericMethod(table.ClrType, typeof(FlowRow)), source.Expression, Expression.Quote(Expression.Lambda(init, entity)));
        var rows = await source.Provider.CreateQuery<FlowRow>(projection).ToListAsync(cancellationToken);

        foreach (var row in rows)
        {
            for (var i = 0; i < row.Extensions.Length; i++)
            {
                if (row.Extensions[i] is TableExtension companion)
                {
                    companion.IsPersisted = true;
                    row.Entity.AttachExtension(companion);
                }
            }
            for (var i = 0; i < flows.Count; i++)
                flows[i].SetValue(row.Entity, row.Values[i]);
        }
        return rows.Select(r => r.Entity).ToList();
    }

    /// <summary>La fila compañera de la extensión de tabla para la fila <paramref name="entity"/>: <c>ext.Where(x => x.SystemId == e.SystemId).FirstOrDefault()</c>, o null.</summary>
    public static Expression ExtensionRow(TableMetadata extension, Expression entity, Func<TableMetadata, IQueryable> sources)
        => Expression.Call(FirstOrDefault.MakeGenericMethod(extension.ClrType), ExtensionRows(extension, entity, sources));

    /// <summary>La consulta de la fila compañera (cero o una fila), para proyectar un valor suyo con <c>Select(...).FirstOrDefault()</c>.</summary>
    public static Expression ExtensionRows(TableMetadata extension, Expression entity, Func<TableMetadata, IQueryable> sources)
    {
        var row = Expression.Parameter(extension.ClrType, "x");
        var predicate = Expression.Lambda(Expression.Equal(
            Expression.Property(row, nameof(TableEntity.SystemId)),
            Expression.Property(entity, nameof(TableEntity.SystemId))), row);
        return Expression.Call(Where.MakeGenericMethod(extension.ClrType), sources(extension).Expression, Expression.Quote(predicate));
    }

    /// <summary>Una fila, los valores de sus campos calculados y sus filas de extensión, en el orden en que se pidieron.</summary>
    public sealed class FlowRow
    {
        public TableEntity Entity { get; set; } = null!;
        public object?[] Values { get; set; } = [];
        public TableEntity?[] Extensions { get; set; } = [];
    }

    /// <summary>Iguala la anulabilidad de los dos lados de una comparación (<c>int</c> con <c>int?</c>).</summary>
    private static (Expression Left, Expression Right) Align(Expression left, Expression right)
    {
        if (left.Type == right.Type) return (left, right);
        if (Nullable.GetUnderlyingType(left.Type) == right.Type) return (left, Expression.Convert(right, left.Type));
        if (Nullable.GetUnderlyingType(right.Type) == left.Type) return (Expression.Convert(left, right.Type), right);
        return (left, right);
    }

    private static Expression AsNullable(Expression value) =>
        value.Type.IsValueType && Nullable.GetUnderlyingType(value.Type) is null ? Expression.Convert(value, typeof(Nullable<>).MakeGenericType(value.Type)) : value;

    /// <summary>La sobrecarga de <c>Sum</c> o <c>Average</c> cuyo selector devuelve <paramref name="type"/>.</summary>
    private static MethodInfo Aggregate(string name, Type type) => typeof(Queryable).GetMethods()
        .Single(m => m.Name == name && m.GetParameters().Length == 2
            && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments() is [_, var result] && result == type);

    private static readonly MethodInfo Where = typeof(Queryable).GetMethods()
        .Single(m => m.Name == nameof(Queryable.Where) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2);
    private static readonly MethodInfo Select = typeof(Queryable).GetMethods()
        .Single(m => m.Name == nameof(Queryable.Select) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2);
    private static readonly MethodInfo OrderBy = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.OrderBy) && m.GetParameters().Length == 2);
    private static readonly MethodInfo ThenBy = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.ThenBy) && m.GetParameters().Length == 2);
    private static readonly MethodInfo Count = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.Count) && m.GetParameters().Length == 1);
    private static readonly MethodInfo Any = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.Any) && m.GetParameters().Length == 1);
    private static readonly MethodInfo FirstOrDefault = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.FirstOrDefault) && m.GetParameters().Length == 1);
    private static readonly MethodInfo MinOf = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.Min) && m.GetParameters().Length == 2 && m.GetGenericArguments().Length == 2);
    private static readonly MethodInfo MaxOf = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.Max) && m.GetParameters().Length == 2 && m.GetGenericArguments().Length == 2);
}
