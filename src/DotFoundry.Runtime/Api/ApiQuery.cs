using System.Linq.Expressions;
using Microsoft.OData;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;

namespace DotFoundry.Runtime.Api;

/// <summary>Una petición de OData que no se puede atender tal como viene (opción mal escrita, propiedad que no existe...): 400.</summary>
public sealed class ApiRequestException(string message, string code = "BadRequest") : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Lo que pide una consulta de OData sobre un conjunto, ya traducido a la consulta de la plataforma.</summary>
public sealed record ApiQueryOptions(
    ListQuery Query,
    IReadOnlyList<ApiFieldMetadata> Select,
    IReadOnlyList<ApiPartMetadata> Expand,
    bool Count,
    int? Top,
    bool Keyset = false);

/// <summary>
/// Traduce <c>$filter</c>, <c>$orderby</c>, <c>$select</c>, <c>$expand</c>, <c>$top</c>, <c>$skip</c> y <c>$count</c> de
/// OData v4 (analizados por <c>Microsoft.OData.Core</c> contra el modelo EDM) a un <see cref="ListQuery"/>: el filtro es
/// una <see cref="ListQuery.Condition"/> cuyos campos se leen con <see cref="TableQuery.ValueOf"/> y cuyas comparaciones son
/// las de la lista (<see cref="TableQuery.Condition"/>), así que los calculados, los de extensión y el texto sin
/// distinguir mayúsculas se comportan como en la UI.
/// </summary>
public static class ApiQuery
{
    public static ApiQueryOptions Parse(ApiModel model, ApiEntity entity, IReadOnlyDictionary<string, string> options, DateTimeOffset now)
    {
        var known = new[] { "$filter", "$orderby", "$select", "$expand", "$top", "$skip", "$skiptoken", "$count", "$schemaversion", "tenant", "company" };
        foreach (var key in options.Keys.Where(k => k.StartsWith('$') && !known.Contains(k, StringComparer.Ordinal)))
            throw new ApiRequestException($"The query option '{key}' is not supported.");
        var parser = new ODataQueryOptionParser(model.Edm, entity.Type, entity.Set,
            options.Where(o => o.Key is "$filter" or "$orderby" or "$select" or "$expand" or "$top" or "$skip" or "$count").ToDictionary(o => o.Key, o => o.Value))
        {
            Resolver = new StringAsEnumResolver { EnableCaseInsensitive = false },
        };
        try
        {
            var table = entity.Page.Table;
            var filter = parser.ParseFilter();
            ListCondition? condition = filter is null ? null : (parameter, sources) => Node(filter.Expression, entity, parameter, sources, now);

            var sort = new List<ListSort>();
            for (var clause = parser.ParseOrderBy(); clause is not null; clause = clause.ThenBy)
            {
                var field = Property(clause.Expression, entity) ?? throw new ApiRequestException("$orderby only accepts properties of the entity.");
                sort.Add(new ListSort(field.JsonKeys is { } keys ? $"{field.Field.Key}/{string.Join("/", keys)}" : field.Field.Key, clause.Direction == OrderByDirection.Descending));
            }

            var select = new List<ApiFieldMetadata>();
            var expand = new List<ApiPartMetadata>();
            if (parser.ParseSelectAndExpand() is { } selectExpand)
            {
                foreach (var item in selectExpand.SelectedItems)
                {
                    switch (item)
                    {
                        case PathSelectItem { SelectedPath.FirstSegment: PropertySegment property }:
                            select.Add(entity.Api.FindField(property.Property.Name)!);
                            break;
                        case ExpandedNavigationSelectItem expanded when expanded.PathToNavigationProperty.FirstSegment is NavigationPropertySegment navigation:
                            if (expanded.FilterOption is not null || expanded.OrderByOption is not null || expanded.TopOption is not null || expanded.SkipOption is not null
                                || expanded.SelectAndExpand is { AllSelected: false })
                                throw new ApiRequestException("Query options inside $expand are not supported.");
                            expand.Add(entity.Api.Parts.Single(p => p.Name == navigation.NavigationProperty.Name));
                            break;
                    }
                }
            }
            if (select.Count > 0 && select.All(f => f.Name != "id"))
                select.Insert(0, entity.Api.Fields[0]);

            var top = parser.ParseTop();
            var skip = parser.ParseSkip();
            if (top < 0 || skip < 0)
                throw new ApiRequestException("$top and $skip must not be negative.");
            var take = (int)Math.Min(top ?? entity.Api.PageSize, entity.Api.PageSize);
            // Sin $orderby, las filas van por SystemId y la página siguiente se pide por la última que se vio ($skiptoken):
            // quien sincroniza mientras otro inserta no se salta ni repite filas, y las páginas profundas no recorren las
            // anteriores (hallazgo 13 del informe de solidez, 03/12/2026). Con $orderby, $skip como siempre.
            var keyset = sort.Count == 0 && skip is null;
            if (options.TryGetValue("$skiptoken", out var token))
            {
                if (!keyset || !Guid.TryParse(token, out var after))
                    throw new ApiRequestException("$skiptoken is only valid as given in @odata.nextLink, without $orderby or $skip.");
                var previous = condition;
                condition = (parameter, sources) =>
                {
                    var greater = Expression.GreaterThan(
                        Expression.Property(parameter, nameof(DotFoundry.Tables.TableEntity.SystemId)), Expression.Constant(after));
                    return previous is null ? greater : Expression.AndAlso(previous(parameter, sources), greater);
                };
            }
            if (keyset)
                sort.Add(new ListSort(table.Field(nameof(DotFoundry.Tables.TableEntity.SystemId)).Key));
            var query = new ListQuery { Sort = sort, Skip = (int)(skip ?? 0), Take = take, Condition = condition };
            return new ApiQueryOptions(query, select, expand, parser.ParseCount() == true, top is null ? null : (int)top, keyset);
        }
        catch (ODataException ex)
        {
            throw new ApiRequestException(ex.Message);
        }
    }

    /// <summary>
    /// La propiedad de la entidad a la que se refiere un nodo (quitando conversiones), o null. Una clave de un campo JSON
    /// (<c>attributes/segment</c>, propiedad abierta de un valor <c>Edm.Untyped</c>) es esa ruta, de texto.
    /// </summary>
    private static ApiFieldMetadata? Property(SingleValueNode node, ApiEntity entity)
    {
        while (node is ConvertNode convert) node = convert.Source;
        if (node is SingleValueOpenPropertyAccessNode open)
        {
            var keys = new List<string>();
            SingleValueNode current = open;
            while (current is SingleValueOpenPropertyAccessNode step)
            {
                keys.Insert(0, step.Name);
                current = step.Source;
            }
            var rootName = current switch { SingleComplexNode complex => complex.Property.Name, SingleValuePropertyAccessNode property => property.Property.Name, _ => null };
            if (rootName is null || entity.Api.FindField(rootName) is not { Field.IsJson: true } json)
                return null;
            return new ApiFieldMetadata($"{json.Name}/{string.Join("/", keys)}", json.Field, ReadOnly: true) { JsonKeys = [.. keys] };
        }
        return node is SingleValuePropertyAccessNode access ? entity.Api.FindField(access.Property.Name) : null;
    }

    private static Expression Value(ApiFieldMetadata field, ApiEntity entity, ParameterExpression parameter, Func<TableMetadata, IQueryable>? sources)
        => field.JsonKeys is { } keys
            ? TableQuery.Target(entity.Page.Table, $"{field.Field.Key}/{string.Join("/", keys)}", parameter, sources).Value
            : TableQuery.ValueOf(entity.Page.Table, field.Field, parameter, sources);

    /// <summary>El tipo por el que se compara: el texto de una clave JSON o el del campo.</summary>
    private static Type TypeOf(ApiFieldMetadata field) => field.JsonKeys is null ? FieldControls.Underlying(field.Field.ClrType) : typeof(string);

    private static Expression Node(SingleValueNode node, ApiEntity entity, ParameterExpression parameter, Func<TableMetadata, IQueryable>? sources, DateTimeOffset now)
    {
        switch (node)
        {
            case ConvertNode convert:
                return Node(convert.Source, entity, parameter, sources, now);
            case BinaryOperatorNode { OperatorKind: BinaryOperatorKind.And } and:
                return Expression.AndAlso(Node(and.Left, entity, parameter, sources, now), Node(and.Right, entity, parameter, sources, now));
            case BinaryOperatorNode { OperatorKind: BinaryOperatorKind.Or } or:
                return Expression.OrElse(Node(or.Left, entity, parameter, sources, now), Node(or.Right, entity, parameter, sources, now));
            case UnaryOperatorNode { OperatorKind: UnaryOperatorKind.Not } not:
                return Expression.Not(Node(not.Operand, entity, parameter, sources, now));
            case BinaryOperatorNode comparison:
                return Comparison(comparison, entity, parameter, sources, now);
            case SingleValuePropertyAccessNode when Property(node, entity) is { } flag && FieldControls.Underlying(flag.Field.ClrType) == typeof(bool):
                return Condition(flag, ListOperator.IsTrue, null, entity, parameter, sources, now);
            case SingleValueFunctionCallNode call when call.Name is "contains" or "startswith" or "endswith":
            {
                var arguments = call.Parameters.ToList();
                if (arguments.Count != 2 || Property((SingleValueNode)arguments[0], entity) is not { } field || Constant((SingleValueNode)arguments[1]) is not string text)
                    throw new ApiRequestException($"{call.Name}() needs a text property and a text literal.");
                var op = call.Name switch { "contains" => ListOperator.Contains, "startswith" => ListOperator.StartsWith, _ => ListOperator.EndsWith };
                return Condition(field, op, text, entity, parameter, sources, now);
            }
            case InNode @in when Property(@in.Left, entity) is { } field && @in.Right is CollectionConstantNode values:
            {
                var type = TypeOf(field);
                var items = values.Collection.Select(c => Literal(c.Value, type, EnumOf(field))).Where(v => v is not null).Cast<object>().ToArray();
                return Condition(field, ListOperator.In, items, entity, parameter, sources, now);
            }
            default:
                throw new ApiRequestException($"This $filter expression is not supported ({node.Kind}); use comparisons, and/or/not, contains, startswith, endswith and in.");
        }
    }

    private static Expression Comparison(BinaryOperatorNode node, ApiEntity entity, ParameterExpression parameter, Func<TableMetadata, IQueryable>? sources, DateTimeOffset now)
    {
        var (field, constantNode, kind) = Property(node.Left, entity) is { } left
            ? (left, node.Right, node.OperatorKind)
            : Property(node.Right, entity) is { } right
                ? (right, node.Left, Mirror(node.OperatorKind))
                : throw new ApiRequestException("A comparison in $filter needs a property on one side and a literal on the other.");
        var raw = Constant(constantNode);
        if (constantNode is not ConstantNode && constantNode is not ConvertNode)
            throw new ApiRequestException("A comparison in $filter needs a property on one side and a literal on the other.");
        var type = TypeOf(field);
        if (raw is null)
        {
            var value = Value(field, entity, parameter, sources);
            var isNull = value.Type.IsValueType && Nullable.GetUnderlyingType(value.Type) is null
                ? (Expression)Expression.Constant(false)
                : Expression.Equal(value, Expression.Constant(null, value.Type));
            return kind switch
            {
                BinaryOperatorKind.Equal => isNull,
                BinaryOperatorKind.NotEqual => Expression.Not(isNull),
                _ => throw new ApiRequestException("null can only be compared with eq or ne."),
            };
        }
        var literal = Literal(raw, type, EnumOf(field));
        var op = kind switch
        {
            BinaryOperatorKind.Equal => ListOperator.Equals,
            BinaryOperatorKind.NotEqual => ListOperator.NotEquals,
            BinaryOperatorKind.GreaterThan => ListOperator.GreaterThan,
            BinaryOperatorKind.GreaterThanOrEqual => ListOperator.GreaterOrEqual,
            BinaryOperatorKind.LessThan => ListOperator.LessThan,
            BinaryOperatorKind.LessThanOrEqual => ListOperator.LessOrEqual,
            _ => throw new ApiRequestException($"The operator {kind} is not supported in $filter."),
        };
        if (type == typeof(bool) && op is ListOperator.Equals or ListOperator.NotEquals)
            op = (literal is true) == (op == ListOperator.Equals) ? ListOperator.IsTrue : ListOperator.IsFalse;
        return Condition(field, op, literal, entity, parameter, sources, now);
    }

    private static Expression Condition(ApiFieldMetadata field, ListOperator op, object? value, ApiEntity entity, ParameterExpression parameter, Func<TableMetadata, IQueryable>? sources, DateTimeOffset now)
    {
        try
        {
            return TableQuery.Condition(Value(field, entity, parameter, sources), field.JsonKeys is null ? field.Field.ClrType : typeof(string), new ListFilter(field.JsonKeys is null ? field.Field.Key : field.Name, op, value), now, values: EnumOf(field));
        }
        catch (ListQueryException ex)
        {
            throw new ApiRequestException(ex.Message);
        }
    }

    private static BinaryOperatorKind Mirror(BinaryOperatorKind kind) => kind switch
    {
        BinaryOperatorKind.GreaterThan => BinaryOperatorKind.LessThan,
        BinaryOperatorKind.GreaterThanOrEqual => BinaryOperatorKind.LessThanOrEqual,
        BinaryOperatorKind.LessThan => BinaryOperatorKind.GreaterThan,
        BinaryOperatorKind.LessThanOrEqual => BinaryOperatorKind.GreaterThanOrEqual,
        _ => kind,
    };

    private static object? Constant(SingleValueNode node)
    {
        while (node is ConvertNode convert) node = convert.Source;
        return node is ConstantNode constant ? constant.Value : null;
    }

    /// <summary>Un literal de OData convertido al tipo .NET del campo.</summary>
    public static object? Literal(object? value, Type type) => Literal(value, type, null);

    /// <summary>Los valores del enumerado del campo en el entorno, o null si no es enumerado o se filtra por una clave JSON.</summary>
    private static EnumMetadata? EnumOf(ApiFieldMetadata field) => field.JsonKeys is null ? field.Field.Enum : null;

    /// <summary>Como <see cref="Literal(object?, Type)"/>; un <see cref="Tables.ExtensibleEnum{T}"/> se lee por su nombre con los valores del entorno.</summary>
    public static object? Literal(object? value, Type type, EnumMetadata? values)
    {
        try
        {
            // ODL 8 todavía entrega Date y TimeOfDay (en ODL 9 serán DateOnly y TimeOnly, que también se aceptan).
#pragma warning disable CS0618
            return value switch
            {
                null => null,
                ODataEnumValue enumValue when type.IsEnum => Enum.Parse(type, enumValue.Value, ignoreCase: true),
                string text when type.IsEnum => Enum.Parse(type, text, ignoreCase: true),
                ODataEnumValue enumValue when EnumMetadata.IsEnum(type) => TableQuery.Convert(enumValue.Value, type, values),
                string text when EnumMetadata.IsEnum(type) => TableQuery.Convert(text, type, values),
                Date date => type == typeof(DateOnly) ? new DateOnly(date.Year, date.Month, date.Day) : TableQuery.Convert(date.ToString(), type),
                TimeOfDay time => new TimeOnly(time.Hours, time.Minutes, time.Seconds, (int)time.Milliseconds),
                DateTimeOffset at when type == typeof(DateOnly) => DateOnly.FromDateTime(at.UtcDateTime),
                DateOnly date => type == typeof(DateOnly) ? date : TableQuery.Convert(date.ToString("yyyy-MM-dd"), type),
                TimeOnly time => time,
                _ => TableQuery.Convert(value, type),
            };
#pragma warning restore CS0618
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidCastException or OverflowException or ListQueryException)
        {
            throw new ApiRequestException($"'{value}' is not a valid {type.Name}.");
        }
    }
}
