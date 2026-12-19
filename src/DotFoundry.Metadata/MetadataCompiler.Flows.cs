using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

public static partial class MetadataCompiler
{
    /// <summary>
    /// Runs the table's <c>IComputedFields&lt;T&gt;.Computed</c> once and returns its definitions, or null when it has none
    /// or the method is not valid (reported here). A table extension can only declare FlowFields.
    /// </summary>
    private static List<ComputedDefinition>? ComputedDefinitions(TableMetadata table, List<MetadataError> errors)
    {
        var type = table.ClrType;
        var contract = type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IComputedFields<>));
        if (contract is null)
            return null;
        if (contract.GetGenericArguments()[0] != type)
        {
            errors.Add(new(MetadataErrorCodes.InvalidComputedFieldsType,
                $"Table '{type.Name}' implements IComputedFields<{contract.GetGenericArguments()[0].Name}>; it must be IComputedFields<{type.Name}>.", type.FullName));
            return null;
        }
        var builder = Activator.CreateInstance(typeof(ComputedBuilder<>).MakeGenericType(type))!;
        try
        {
            type.GetInterfaceMap(contract).TargetMethods.Single().Invoke(null, [builder]);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            errors.Add(new(MetadataErrorCodes.MissingComputedDefinition, $"{type.Name}.Computed failed: {e.InnerException.Message}", type.FullName));
            return null;
        }
        var definitions = (List<ComputedDefinition>)builder.GetType().GetProperty("Definitions", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(builder)!;
        if (table.IsExtension && definitions.Any(d => d.Kind is not (ComputedKind.Flow or ComputedKind.None)))
        {
            errors.Add(new(MetadataErrorCodes.ComputedNotAllowedHere,
                $"Table extension '{type.Name}' has computed fields other than FlowFields; those are declared in tables, not in table extensions.", type.FullName));
            return null;
        }
        return definitions;
    }

    /// <summary>
    /// The table's FlowFields (<c>Sum</c>, <c>Count</c>… in <c>IComputedFields&lt;T&gt;</c>), compiled into
    /// <see cref="FieldMetadata.Flow"/> once every table exists, before the <c>Sql</c> computed fields that can use them.
    /// </summary>
    private static void ResolveFlows(TableMetadata table, List<ComputedDefinition>? definitions, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors)
    {
        foreach (var definition in definitions ?? [])
        {
            if (definition is not { Kind: ComputedKind.Flow, Definitions: 1, Flow: { } flow }) continue;
            var field = table.Fields.FirstOrDefault(f => f.IsComputed && f.Property.Name == definition.Property.Name);
            if (field is null) continue;
            field.Flow = CompileFlow(table, field, flow, tables, errors, $"{table.ClrType.FullName}.{field.Property.Name}");
        }
    }

    /// <summary>
    /// A FlowField may filter its source by a calculated field of that table (the status of the task it depends on), but
    /// only one level deep, and never by one calculated in memory.
    /// </summary>
    private static void CheckFlowSources(List<TableMetadata> tables, List<MetadataError> errors)
    {
        foreach (var field in tables.SelectMany(t => t.Fields).Where(f => f.Flow is not null))
        {
            var nested = field.Flow!.Filters.Select(f => f.SourceField).FirstOrDefault(f => f.Flow?.Filters.Any(i => !i.SourceField.IsStored) == true);
            if (nested is not null)
                errors.Add(new(MetadataErrorCodes.InvalidFlowField,
                    $"FlowField '{field.Owner.ClrType.Name}.{field.Property.Name}' filters {nested.Owner.ClrType.Name}.{nested.Property.Name}, a FlowField that itself filters by a calculated field; only one level is allowed.",
                    $"{field.Owner.ClrType.FullName}.{field.Property.Name}"));
        }
    }

    private static FlowFieldMetadata? CompileFlow(TableMetadata table, FieldMetadata field, FlowDefinition definition, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors, string name)
    {
        var prefix = $"FlowField '{table.ClrType.Name}.{field.Property.Name}'";
        if (!tables.TryGetValue(definition.Source, out var source) || source.IsExtension)
        {
            errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"{prefix} reads {definition.Source.Name}, which is not an installed table.", name));
            return null;
        }

        FieldMetadata? sourceField = null;
        if (definition.Field is not null)
        {
            var body = Unconvert(definition.Field.Body);
            sourceField = body is MemberExpression { Member: PropertyInfo property } member && member.Expression == definition.Field.Parameters[0]
                ? source.Fields.FirstOrDefault(f => f.Property.Name == property.Name) : null;
            if (sourceField is null || !sourceField.IsStored)
            {
                errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"{prefix} reads '{definition.Field}', which is not a stored field of {source.ClrType.Name}.", name));
                return null;
            }
        }

        var expected = ExpectedFlowType(definition.Method, sourceField?.ClrType);
        if (expected is null)
        {
            errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"{prefix} cannot {definition.Method.ToString().ToLowerInvariant()} a {sourceField!.ClrType.Name}.", name));
            return null;
        }
        if (field.ClrType != expected)
        {
            errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"{prefix} must be of type {TypeName(expected)} for {definition.Method}, not {TypeName(field.ClrType)}.", name));
            return null;
        }

        var filters = new List<FlowFilterMetadata>();
        if (definition.Where is not null)
        {
            var row = definition.Where.Parameters[0];
            var parameter = definition.Where.Parameters[1];
            foreach (var part in Conjuncts(new ConstantFolder().Visit(definition.Where.Body)!))
            {
                var (filter, problem) = FlowCondition(part, table, row, source, parameter);
                if (filter is null)
                {
                    // A filter text that does not parse is the filter syntax error every other filter gives.
                    var code = problem!.StartsWith("the filter '", StringComparison.Ordinal) ? MetadataErrorCodes.InvalidFilter : MetadataErrorCodes.InvalidFlowField;
                    errors.Add(new(code, $"{prefix} has a condition that cannot be used: {problem} ('{part}').", name));
                    return null;
                }
                filters.Add(filter);
            }
        }
        return new FlowFieldMetadata(definition.Method, source, sourceField, filters);
    }

    /// <summary>
    /// One part of a FlowField condition: a source field compared with a row field or a constant, a constant list's
    /// <c>Contains</c>, <c>Matches</c> with a FlowFilter field, or <c>MatchesFilter</c> with a filter text.
    /// </summary>
    private static (FlowFilterMetadata? Filter, string? Problem) FlowCondition(Expression part, TableMetadata table, ParameterExpression row, TableMetadata source, ParameterExpression parameter)
    {
        FieldMetadata? SourceField(Expression e)
            => Unconvert(e) is MemberExpression { Member: PropertyInfo property } member && member.Expression == parameter
                ? source.Fields.FirstOrDefault(f => f.Property.Name == property.Name) : null;

        // x.Field, or x.Base().Field in a table extension.
        FieldMetadata? RowField(Expression e)
        {
            if (Unconvert(e) is not MemberExpression { Member: PropertyInfo property } member) return null;
            if (member.Expression == row)
                return table.Fields.FirstOrDefault(f => f.Property.Name == property.Name && !(table.IsExtension && f.IsSystem));
            if (member.Expression is MethodCallExpression { Method.Name: nameof(TableExtension<TableEntity>.Base), Object: var target } call && target == row
                && call.Method.DeclaringType is { IsGenericType: true } declaring && declaring.GetGenericTypeDefinition() == typeof(TableExtension<>))
                return table.Extends?.Fields.FirstOrDefault(f => f.Property.Name == property.Name);
            return null;
        }

        static bool SameType(FieldMetadata a, FieldMetadata b)
            => (Nullable.GetUnderlyingType(a.ClrType) ?? a.ClrType) == (Nullable.GetUnderlyingType(b.ClrType) ?? b.ClrType);

        object? ValueFor(FieldMetadata on, object? value)
        {
            var type = Nullable.GetUnderlyingType(on.ClrType) ?? on.ClrType;
            // Enums are compared as their number in an expression tree: the condition keeps the enum value.
            return value is not null && type.IsEnum && value.GetType() != type ? Enum.ToObject(type, value) : value;
        }

        string? CheckSource(FieldMetadata on)
            => on.IsFlowFilter || on.IsVariable ? $"{source.ClrType.Name}.{on.Property.Name} is not a stored or calculated field" : null;

        if (SourceField(part) is { } flag && (Nullable.GetUnderlyingType(flag.ClrType) ?? flag.ClrType) == typeof(bool))
            return CheckSource(flag) is { } p1 ? (null, p1) : (new FlowFilterMetadata(flag, null, true), null);
        if (part is UnaryExpression { NodeType: ExpressionType.Not } not && SourceField(not.Operand) is { } negated
            && (Nullable.GetUnderlyingType(negated.ClrType) ?? negated.ClrType) == typeof(bool))
            return CheckSource(negated) is { } p2 ? (null, p2) : (new FlowFilterMetadata(negated, null, false), null);

        if (part is MethodCallExpression call)
        {
            if (call.Method.DeclaringType == typeof(FlowFilters) && call.Method.Name == nameof(FlowFilters.Matches))
            {
                if (RowField(call.Arguments[0]) is not { IsFlowFilter: true } flowFilter)
                    return (null, "Matches is called on a FlowFilter field of the row");
                if (SourceField(call.Arguments[1]) is not { } on || CheckSource(on) is not null || !SameType(on, flowFilter))
                    return (null, $"Matches takes a field of {source.ClrType.Name} of the same type as {flowFilter.Property.Name}");
                return (new FlowFilterMetadata(on, flowFilter, null), null);
            }
            if (call.Method.DeclaringType == typeof(FlowFilters) && call.Method.Name == nameof(FlowFilters.MatchesFilter))
            {
                if (SourceField(call.Arguments[0]) is not { } on || CheckSource(on) is not null)
                    return (null, $"MatchesFilter is called on a field of {source.ClrType.Name}");
                if (call.Arguments[1] is not ConstantExpression { Value: string text })
                    return (null, "MatchesFilter takes a constant text");
                if (FilterExpression.Validate(text, on.ClrType, on.Enum) is { } problem)
                    return (null, $"the filter '{text}' is not valid: {problem}");
                return (new FlowFilterMetadata(on, null, null, text), null);
            }
            if (call.Method.Name == nameof(Enumerable.Contains))
            {
                var (list, item) = call.Object is not null ? (call.Object, call.Arguments[0]) : (call.Arguments[0], call.Arguments[^1]);
                if (list is MethodCallExpression { Method.Name: "op_Implicit" } span) list = span.Arguments[0];
                if (SourceField(item) is not { } on || CheckSource(on) is not null)
                    return (null, $"Contains looks a field of {source.ClrType.Name} up in a constant list");
                if (list is not ConstantExpression { Value: System.Collections.IEnumerable values and not string })
                    return (null, "Contains needs a constant list");
                return (new FlowFilterMetadata(on, null, values.Cast<object?>().Select(v => ValueFor(on, v)).ToArray()) { In = true }, null);
            }
            return (null, $"'{call.Method.Name}' is not allowed; use comparisons, Contains on a constant list, Matches or MatchesFilter");
        }

        if (part is not BinaryExpression { NodeType: ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual
            or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual } binary || binary.Method is { IsSpecialName: false })
            return (null, "only comparisons joined with && are allowed (use Contains on a constant list instead of ||)");
        var (left, right, op) = (binary.Left, binary.Right, binary.NodeType);
        if (SourceField(left) is null && SourceField(right) is not null)
            (left, right, op) = (right, left, op switch
            {
                ExpressionType.LessThan => ExpressionType.GreaterThan, ExpressionType.LessThanOrEqual => ExpressionType.GreaterThanOrEqual,
                ExpressionType.GreaterThan => ExpressionType.LessThan, ExpressionType.GreaterThanOrEqual => ExpressionType.LessThanOrEqual,
                _ => op,
            });
        if (SourceField(left) is not { } field)
            return (null, $"one side of each comparison is a field of {source.ClrType.Name}");
        if (CheckSource(field) is { } p3)
            return (null, p3);
        if (RowField(right) is { } with)
        {
            if (op != ExpressionType.Equal)
                return (null, "a field of the row can only be compared with ==");
            if (with.IsCalculated || with.IsFlowFilter)
                return (null, $"{with.Property.Name} is not a stored field of the row (use Matches for a FlowFilter field)");
            if (!SameType(field, with))
                return (null, $"{source.ClrType.Name}.{field.Property.Name} ({TypeName(field.ClrType)}) and {with.Property.Name} ({TypeName(with.ClrType)}) have different types");
            return (new FlowFilterMetadata(field, with, null), null);
        }
        if (Unconvert(right) is not ConstantExpression constant)
            return (null, "the other side of a comparison is a field of the row or a constant");
        if (constant.Value is null && op is not (ExpressionType.Equal or ExpressionType.NotEqual))
            return (null, "null can only be compared with == or !=");
        return (new FlowFilterMetadata(field, null, ValueFor(field, constant.Value)) { Operator = op }, null);
    }

    /// <summary>Evaluates once whatever does not depend on a lambda parameter (an enum value, a list, a captured variable).</summary>
    private sealed class ConstantFolder : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node)
        {
            if (node is null or ConstantExpression or LambdaExpression || node.Type.IsByRefLike || node.Type == typeof(void) || UsesParameter(node))
                return base.Visit(node);
            try
            {
                return Expression.Constant(Expression.Lambda<Func<object?>>(Expression.Convert(node, typeof(object))).Compile()(), node.Type);
            }
            catch (Exception)
            {
                return base.Visit(node);
            }
        }

        private static bool UsesParameter(Expression node)
        {
            var finder = new Finder();
            finder.Visit(node);
            return finder.Found;
        }

        private sealed class Finder : ExpressionVisitor
        {
            public bool Found { get; private set; }

            protected override Expression VisitParameter(ParameterExpression node)
            {
                Found = true;
                return node;
            }
        }
    }
}
