using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

public static partial class MetadataCompiler
{
    private const string NoSeriesSchema = "dotfoundry";
    private const string NoSeriesTable = "no_series";
    private const string EmailAccountTable = "email_account";

    /// <summary>
    /// Fills <see cref="FieldMetadata.Relation"/>, <see cref="FieldMetadata.Relations"/> and <see cref="FieldMetadata.Flow"/>
    /// for every table: first each table's own relations, then the branches table extensions add to fields of the tables
    /// they extend, and finally the references the framework checks on delete.
    /// </summary>
    private static void ResolveAllRelations(List<TableMetadata> tables, Dictionary<Type, TableMetadata> tablesByType, List<MetadataError> errors, List<MetadataError> warnings)
    {
        var added = new List<(TableMetadata Table, RelationDefinition Definition)>();
        foreach (var table in tables)
            added.AddRange(ResolveRelations(table, tablesByType, errors, warnings).Select(d => (table, d)));
        foreach (var group in added.GroupBy(a => (a.Definition.Row, a.Definition.Field.Name)))
            ResolveAddedBranches(group.First().Table, group.Select(g => g.Definition).ToList(), tablesByType, errors, warnings);
        foreach (var table in tables)
            table.CheckedRelations = [.. table.Fields.Where(f => f.Relations.Any(r => r.IsChecked))];
        ResolveConditionalReferences(tables);
    }

    /// <summary>
    /// The table's relations (<see cref="TableRelationAttribute"/> and <see cref="ITableRelations{TEntity}"/>) and
    /// FlowFields. Returns the branches it adds to fields of the table it extends, which are resolved once every table has
    /// its own.
    /// </summary>
    private static List<RelationDefinition> ResolveRelations(TableMetadata table, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors, List<MetadataError> warnings)
    {
        var declared = RelationDefinitions(table, errors);
        var own = declared.Where(d => !d.IsBase).ToLookup(d => d.Field.Name);
        foreach (var definition in declared.Where(d => !d.IsBase && table.Fields.All(f => f.Property.Name != d.Field.Name || f.IsSystem)))
            errors.Add(new(MetadataErrorCodes.InvalidRelationDeclaration,
                $"{table.ClrType.Name}.Relations declares a relation for '{definition.Field.Name}', which is not a field of {table.ClrType.Name}.", table.ClrType.FullName));
        var added = declared.Where(d => d.IsBase).ToList();
        if (added.Count > 0 && (table.Extends is null || added.Any(d => d.Row != table.Extends.ClrType)))
        {
            errors.Add(new(MetadataErrorCodes.InvalidRelationDeclaration,
                $"{table.ClrType.Name}.Relations adds branches with Base<T>(); only a table extension can, and T must be the table it extends.", table.ClrType.FullName));
            added.Clear();
        }

        foreach (var field in table.Fields.Where(f => !f.IsSystem))
        {
            var name = $"{table.ClrType.FullName}.{field.Property.Name}";
            var definitions = own[field.Property.Name].ToList();
            if (field.Property.GetCustomAttribute<TableRelationAttribute>() is { } attribute)
            {
                if (definitions.Count > 0)
                {
                    errors.Add(new(MetadataErrorCodes.InvalidRelationDeclaration,
                        $"Field '{table.ClrType.Name}.{field.Property.Name}' has [TableRelation] and also a relation in {table.ClrType.Name}.Relations; declare it in one place.", name));
                    continue;
                }
                if (FromAttribute(table, field, attribute, errors, name) is not { } fromAttribute) continue;
                definitions.Add(fromAttribute);
            }
            // [NoSeriesCode]: relation to the platform's number series table (dotfoundry.no_series), if it is in the model.
            if (definitions.Count == 0 && field.Property.GetCustomAttribute<NoSeriesCodeAttribute>() is not null
                && tables.Values.FirstOrDefault(t => t.Schema == NoSeriesSchema && t.Name == NoSeriesTable) is { } series)
                definitions.Add(Simple(field, table, series, "Description"));
            // [EmailAccountCode]: relation to the environment's email accounts (dotfoundry.email_account).
            if (field.Property.GetCustomAttribute<Email.EmailAccountCodeAttribute>() is not null)
            {
                if (field.ClrType != typeof(string))
                {
                    errors.Add(new(MetadataErrorCodes.InvalidEmailAccountField, $"Field '{table.ClrType.Name}.{field.Property.Name}' has [EmailAccountCode] but is not text.", name));
                    continue;
                }
                if (definitions.Count == 0 && tables.Values.FirstOrDefault(t => t.Schema == NoSeriesSchema && t.Name == EmailAccountTable) is { } accounts)
                    definitions.Add(Simple(field, table, accounts, "Name"));
            }
            var flow = field.Property.GetCustomAttribute<FlowFieldAttribute>();
            if (definitions.Count > 0 && flow is not null)
            {
                errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"Field '{table.ClrType.Name}.{field.Property.Name}' cannot be both a relation and a calculated field.", name));
                continue;
            }
            if (definitions.Count > 0)
                ResolveFieldRelations(table, field, definitions, tables, errors, warnings, name);
            if (flow is not null)
                field.Flow = CompileFlow(table, field, flow, tables, errors, name);
        }
        return added;
    }

    private static RelationDefinition Simple(FieldMetadata field, TableMetadata table, TableMetadata target, string display)
        => new(field.Property, table.ClrType) { Target = target.ClrType, Display = target.ClrType.GetProperty(display) };

    /// <summary>The <see cref="TableRelationAttribute"/> as a relation definition, or null if a name in it does not exist.</summary>
    private static RelationDefinition? FromAttribute(TableMetadata table, FieldMetadata field, TableRelationAttribute attribute, List<MetadataError> errors, string name)
    {
        var definition = new RelationDefinition(field.Property, table.ClrType)
        {
            Target = attribute.Table, ShowKey = attribute.ShowKey, OnDelete = attribute.OnDelete,
        };
        if (attribute.Field is not null)
        {
            definition.TargetField = attribute.Table.GetProperty(attribute.Field);
            if (definition.TargetField is null)
            {
                errors.Add(new(MetadataErrorCodes.InvalidRelation, $"Field '{table.ClrType.Name}.{field.Property.Name}' relates to {attribute.Table.Name}.{attribute.Field}, which does not exist.", name));
                return null;
            }
        }
        if (attribute.DisplayField is not null)
        {
            definition.Display = attribute.Table.GetProperty(attribute.DisplayField);
            if (definition.Display is null)
            {
                errors.Add(new(MetadataErrorCodes.InvalidRelation, $"Field '{table.ClrType.Name}.{field.Property.Name}' shows {attribute.Table.Name}.{attribute.DisplayField}, which does not exist.", name));
                return null;
            }
        }
        return definition;
    }

    /// <summary>The definitions of the table's <see cref="ITableRelations{TEntity}.Relations"/>, in declaration order.</summary>
    private static List<RelationDefinition> RelationDefinitions(TableMetadata table, List<MetadataError> errors)
    {
        var type = table.ClrType;
        var contract = type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ITableRelations<>));
        if (contract is null) return [];
        if (contract.GetGenericArguments()[0] != type)
        {
            errors.Add(new(MetadataErrorCodes.InvalidRelationDeclaration,
                $"Table '{type.Name}' implements ITableRelations<{contract.GetGenericArguments()[0].Name}>; it must be ITableRelations<{type.Name}>.", type.FullName));
            return [];
        }
        var builder = Activator.CreateInstance(typeof(RelationBuilder<>).MakeGenericType(type), nonPublic: true)!;
        try
        {
            type.GetInterfaceMap(contract).TargetMethods.Single().Invoke(null, [builder]);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            errors.Add(new(MetadataErrorCodes.InvalidRelationDeclaration, $"{type.Name}.Relations failed: {e.InnerException.Message}", type.FullName));
            return [];
        }
        var definitions = (List<RelationDefinition>)builder.GetType().GetProperty("Definitions", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(builder)!;
        foreach (var definition in definitions.Where(d => d.Target is null))
            errors.Add(new(MetadataErrorCodes.InvalidRelationDeclaration,
                $"{type.Name}.Relations declares a relation for '{definition.Field.Name}' without its table; add .To<TTable>().", $"{type.FullName}.{definition.Field.Name}"));
        return [.. definitions.Where(d => d.Target is not null)];
    }

    /// <summary>
    /// A field's relations: a single one without <c>When</c> is simple; several, or with <c>When</c>, are conditional:
    /// they are evaluated in order and the "otherwise" one (without <c>When</c>, at most one) goes last.
    /// </summary>
    private static void ResolveFieldRelations(TableMetadata table, FieldMetadata field, List<RelationDefinition> definitions, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors, List<MetadataError> warnings, string name)
    {
        var conditional = definitions.Count > 1 || definitions[0].When is not null;
        var fallbacks = definitions.Count(d => d.When is null);
        if (conditional && fallbacks > 1)
        {
            errors.Add(new(MetadataErrorCodes.AmbiguousRelations, $"Field '{table.ClrType.Name}.{field.Property.Name}' has {fallbacks} relations without When; with several relations, each one needs When except, at most, the last one (the \"else\").", name));
            return;
        }
        if (conditional && field.IsKey)
        {
            errors.Add(new(MetadataErrorCodes.InvalidConditionalRelation, $"Field '{table.ClrType.Name}.{field.Property.Name}' is part of the key and has a conditional relation; a key field can only have a simple relation.", name));
            return;
        }
        var relations = new List<TableRelationMetadata>();
        var i = 0;
        foreach (var definition in definitions.OrderBy(d => d.When is null))
        {
            var constraint = conditional ? $"rel_{table.Name}_{field.Name}_{++i}" : $"fk_{table.Name}_{field.Name}";
            if (CompileRelation(table, field, definition, conditional, tables, errors, warnings, name, constraint) is not { } relation) return;
            relations.Add(relation);
        }
        field.Relations = relations;
        field.Relation = conditional ? null : relations[0];
        field.RelationsExtensible = definitions.Any(d => d.Extensible);
        if (field.RelationsExtensible && definitions.Any(d => d.When is null))
            errors.Add(new(MetadataErrorCodes.InvalidAddedRelation,
                $"Field '{table.ClrType.Name}.{field.Property.Name}' is Extensible() but has a relation without When; a branch added later would never apply.", name));
    }

    /// <summary>The branches a table extension adds to a field of the table it extends, after the field's own.</summary>
    private static void ResolveAddedBranches(TableMetadata extension, List<RelationDefinition> definitions, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors, List<MetadataError> warnings)
    {
        var table = extension.Extends!;
        var field = table.Fields.FirstOrDefault(f => f.Property.Name == definitions[0].Field.Name && !f.IsSystem);
        var name = $"{extension.ClrType.FullName}.{definitions[0].Field.Name}";
        if (field is null || !field.RelationsExtensible || field.Relation is not null)
        {
            errors.Add(new(MetadataErrorCodes.InvalidAddedRelation,
                $"{extension.ClrType.Name}.Relations adds branches to '{table.ClrType.Name}.{definitions[0].Field.Name}', whose relation is not Extensible(); the table's author has to allow it.", name));
            return;
        }
        if (definitions.Any(d => d.When is null))
        {
            errors.Add(new(MetadataErrorCodes.InvalidAddedRelation,
                $"{extension.ClrType.Name}.Relations adds a branch to '{table.ClrType.Name}.{field.Property.Name}' without When; branches added by an extension need When.", name));
            return;
        }
        var relations = field.Relations.ToList();
        foreach (var definition in definitions)
        {
            var constraint = $"rel_{table.Name}_{field.Name}_{relations.Count + 1}";
            if (CompileRelation(table, field, definition, conditional: true, tables, errors, warnings, name, constraint) is not { } relation) return;
            relations.Add(relation);
        }
        field.Relations = relations;
    }

    private static TableRelationMetadata? CompileRelation(TableMetadata table, FieldMetadata field, RelationDefinition definition, bool conditional, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors, List<MetadataError> warnings, string name, string constraint)
    {
        string Where() => $"Field '{table.ClrType.Name}.{field.Property.Name}'";
        if (!tables.TryGetValue(definition.Target!, out var related) || related.IsExtension)
        {
            errors.Add(new(MetadataErrorCodes.InvalidRelation, $"{Where()} relates to {definition.Target!.Name}, which is not an installed table.", name));
            return null;
        }

        // When: over the row holding the field.
        LambdaExpression? when = null;
        Func<TableEntity, bool>? test = null;
        List<FieldMetadata> whenFields = [];
        if (definition.When is not null)
        {
            var check = new RelationExpressionCheck([(definition.When.Parameters[0], table)]);
            var body = check.Visit(definition.When.Body)!;
            if (check.Problem is not null)
            {
                errors.Add(new(MetadataErrorCodes.InvalidRelationCondition, $"{Where()} has a When that cannot be used: {check.Problem} ({definition.When}).", name));
                return null;
            }
            if (check.Used[0].Contains(field))
            {
                errors.Add(new(MetadataErrorCodes.InvalidRelationCondition, $"{Where()} has a When that uses the field itself; a relation cannot depend on its own value.", name));
                return null;
            }
            when = Expression.Lambda(body, definition.When.Parameters);
            whenFields = check.Used[0];
            var entity = Expression.Parameter(typeof(TableEntity), "row");
            test = Expression.Lambda<Func<TableEntity, bool>>(
                new ParameterSwap(definition.When.Parameters[0], Expression.Convert(entity, definition.Row)).Visit(body), entity).Compile();
        }

        // Where: over the row and the related table, split into simple comparisons and the rest.
        LambdaExpression? where = null;
        List<RelationCondition> filters = [];
        LambdaExpression? residual = null;
        List<FieldMetadata> whereFields = [];
        if (definition.Where is not null)
        {
            var check = new RelationExpressionCheck([(definition.Where.Parameters[0], table), (definition.Where.Parameters[1], related)]);
            var body = check.Visit(definition.Where.Body)!;
            if (check.Problem is not null)
            {
                errors.Add(new(MetadataErrorCodes.InvalidRelationFilter, $"{Where()} has a Where that cannot be used: {check.Problem} ({definition.Where}).", name));
                return null;
            }
            where = Expression.Lambda(body, definition.Where.Parameters);
            whereFields = check.Used[0];
            var rest = new List<Expression>();
            foreach (var part in Conjuncts(body))
            {
                if (Simple(part, definition.Where.Parameters[0], table, definition.Where.Parameters[1], related) is { } simple) filters.Add(simple);
                else rest.Add(part);
            }
            if (rest.Count > 0)
                residual = Expression.Lambda(rest.Aggregate(Expression.AndAlso), definition.Where.Parameters);
        }

        // The target: the named field, or the key field the Where does not fix with a row field.
        var relatedKey = related.BusinessKey.ToList();
        var fixedByRow = filters.Where(f => f is { Operator: ExpressionType.Equal, From: not null }).ToList();
        FieldMetadata target;
        if (definition.TargetField is null)
        {
            var open = relatedKey.Where(k => fixedByRow.All(f => f.Field != k)).ToList();
            if (open.Count != 1)
            {
                errors.Add(new(MetadataErrorCodes.InvalidRelation, $"{Where()} relates to {related.ClrType.Name}, whose primary key has {relatedKey.Count} fields; name the target field.", name));
                return null;
            }
            target = open[0];
        }
        else
        {
            var found = related.Fields.FirstOrDefault(f => f.Property.Name == definition.TargetField.Name);
            if (found is null || !found.IsStored)
            {
                errors.Add(new(MetadataErrorCodes.InvalidRelation, $"{Where()} relates to {related.ClrType.Name}.{definition.TargetField.Name}, which is not a stored field.", name));
                return null;
            }
            target = found;
        }
        if (target.IsCalculated || (Nullable.GetUnderlyingType(field.ClrType) ?? field.ClrType) != (Nullable.GetUnderlyingType(target.ClrType) ?? target.ClrType))
        {
            errors.Add(new(MetadataErrorCodes.InvalidRelation, $"{Where()} ({field.ClrType.Name}) must have the type of {related.ClrType.Name}.{target.Property.Name} ({target.ClrType.Name}).", name));
            return null;
        }

        // Unique: SystemId, a single-field key, or a key whose other fields the Where takes from the row.
        List<(FieldMetadata Row, FieldMetadata Target)> keyFields = [];
        var unique = target.Property.Name == nameof(TableEntity.SystemId);
        if (!unique && relatedKey.Contains(target))
        {
            var others = relatedKey.Where(k => k != target).ToList();
            var pairs = others.Select(k => fixedByRow.FirstOrDefault(f => f.Field == k)).ToList();
            if (pairs.All(p => p is not null))
            {
                unique = true;
                keyFields = [.. pairs.Select(p => (p!.From!, p.Field))];
            }
        }

        FieldMetadata? display = null;
        if (definition.Display is not null)
        {
            display = related.Fields.FirstOrDefault(f => f.Property.Name == definition.Display.Name);
            if (display is null)
            {
                errors.Add(new(MetadataErrorCodes.InvalidRelation, $"{Where()} shows {related.ClrType.Name}.{definition.Display.Name}, which is not a field.", name));
                return null;
            }
        }

        var relation = new TableRelationMetadata(related, target, display, definition.OnDelete, constraint)
        {
            When = when, WhenTest = test, WhenFields = whenFields, Where = where, Filters = filters, Residual = residual, WhereFields = whereFields,
            KeyFields = keyFields, ShowKey = definition.ShowKey || display is null, IsConditional = conditional, LookupOnly = definition.LookupOnly,
            IsUnique = unique,
        };

        // A per-company table's key includes the company: only another per-company table (of the same company) can
        // point to it with a foreign key; a shared table relates to it through SystemId or without a foreign key. A
        // virtual table has no foreign key: its lookup searches the session's company (an action's options, for example).
        if (relation.HasForeignKey && related.DataPerCompany && !table.DataPerCompany && !table.IsVirtual && target.Property.Name != nameof(TableEntity.SystemId))
        {
            errors.Add(new(MetadataErrorCodes.RelationAcrossCompanies, $"{Where()} relates to {related.ClrType.Name}.{target.Property.Name}, a per-company key, from a table that is not per company; relate to SystemId or make the table DataPerCompany.", name));
            return null;
        }
        if (relation.HasForeignKey ? definition.OnDelete == RelationDelete.None : definition.OnDelete is RelationDelete.Cascade or RelationDelete.SetNull)
        {
            errors.Add(new(MetadataErrorCodes.InvalidConditionalRelation, relation.HasForeignKey
                ? $"{Where()} uses OnDelete = None, which is only for relations without a foreign key (conditional, or to a field that is not unique)."
                : $"{Where()} has a relation without a foreign key (conditional, lookup only, or to a field that is not unique) with OnDelete = {definition.OnDelete}; it only allows Restrict or None.", name));
            return null;
        }
        // The column is nullable exactly when the field is not required (string? vs string, int? vs int).
        if (definition.OnDelete == RelationDelete.SetNull && field.IsRequired)
        {
            errors.Add(new(MetadataErrorCodes.InvalidRelation, $"{Where()} uses OnDelete = SetNull but does not allow null.", name));
            return null;
        }
        // The framework looks the value up on every save: without an index on the target field, each lookup reads the table.
        if (relation.IsChecked && !relation.IsUnique && !related.IsVirtual
            && !related.Indexes.Any(ix => ix.Fields.Count > 0 && ix.Fields[0] == target) && !(relatedKey.Count > 0 && relatedKey[0] == target))
            warnings.Add(new(MetadataErrorCodes.UnindexedRelationTarget,
                $"{Where()} relates to {related.ClrType.Name}.{target.Property.Name}, which no index starts with; every save looks it up. Add [Index] on {related.ClrType.Name}.",
                name));
        return relation;
    }

    /// <summary>The parts of a chain of <c>&amp;&amp;</c>.</summary>
    private static IEnumerable<Expression> Conjuncts(Expression body)
        => body is BinaryExpression { NodeType: ExpressionType.AndAlso } and ? Conjuncts(and.Left).Concat(Conjuncts(and.Right)) : [body];

    /// <summary>
    /// A part of a <c>Where</c> that compares one field of the related table with a constant or a field of the row
    /// (<c>c.Blocked == false</c>, <c>!c.Blocked</c>, <c>c.AccountNo == x.AccountNo</c>), or null.
    /// </summary>
    private static RelationCondition? Simple(Expression part, ParameterExpression row, TableMetadata table, ParameterExpression target, TableMetadata related)
    {
        FieldMetadata? FieldOf(Expression e, ParameterExpression parameter, TableMetadata owner)
            => Unconvert(e) is MemberExpression { Member: PropertyInfo property } member && member.Expression == parameter
                ? owner.Fields.FirstOrDefault(f => f.Property.Name == property.Name) : null;

        if (FieldOf(part, target, related) is { } flag && (Nullable.GetUnderlyingType(flag.ClrType) ?? flag.ClrType) == typeof(bool))
            return new RelationCondition(flag, ExpressionType.Equal, true, null);
        if (part is UnaryExpression { NodeType: ExpressionType.Not } not && FieldOf(not.Operand, target, related) is { } negated
            && (Nullable.GetUnderlyingType(negated.ClrType) ?? negated.ClrType) == typeof(bool))
            return new RelationCondition(negated, ExpressionType.Equal, false, null);
        if (part is not BinaryExpression { NodeType: ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual
            or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual } binary || binary.Method is { IsSpecialName: false })
            return null;
        var (left, right, op) = (binary.Left, binary.Right, binary.NodeType);
        if (FieldOf(left, target, related) is null && FieldOf(right, target, related) is not null)
            (left, right, op) = (right, left, op switch
            {
                ExpressionType.LessThan => ExpressionType.GreaterThan, ExpressionType.LessThanOrEqual => ExpressionType.GreaterThanOrEqual,
                ExpressionType.GreaterThan => ExpressionType.LessThan, ExpressionType.GreaterThanOrEqual => ExpressionType.LessThanOrEqual,
                _ => op,
            });
        if (FieldOf(left, target, related) is not { } field) return null;
        if (FieldOf(right, row, table) is { } from)
            return op == ExpressionType.Equal ? new RelationCondition(field, op, null, from) : null;
        if (Unconvert(right) is not ConstantExpression constant) return null;
        var value = constant.Value;
        // Enums are compared as their number in an expression tree: the condition keeps the enum value.
        var type = Nullable.GetUnderlyingType(field.ClrType) ?? field.ClrType;
        if (value is not null && type.IsEnum && value.GetType() != type) value = Enum.ToObject(type, value);
        if (value is null && op is not (ExpressionType.Equal or ExpressionType.NotEqual)) return null;
        return new RelationCondition(field, op, value, null);
    }

    private static Expression Unconvert(Expression e) => e is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert ? Unconvert(convert.Operand) : e;

    /// <summary>
    /// The relations without a foreign key pointing to each table, to prevent deleting a referenced row and to carry its key
    /// on rename (the framework does it).
    /// </summary>
    private static void ResolveConditionalReferences(List<TableMetadata> tables)
    {
        var references = tables.SelectMany(t => t.Fields.SelectMany(f => f.Relations
                .Where(r => !r.HasForeignKey && !r.LookupOnly && !r.Table.IsVirtual)
                .Select(r => new RelationReference(f.Owner, f, r))))
            .ToLookup(r => r.Relation.Table);
        foreach (var table in tables)
            table.ConditionalReferences = [.. references[table]];
    }

    /// <summary>
    /// Checks a <c>When</c> or <c>Where</c> against what both memory and SQL can run: stored fields of the given
    /// parameters' tables, constants, comparisons, logic operators, <c>Contains</c> on a constant list and text
    /// <c>StartsWith</c>/<c>EndsWith</c>/<c>Contains</c>. Whatever does not depend on a parameter (an enum value, a
    /// list) is evaluated once into a constant. Records the fields used per parameter.
    /// </summary>
    private sealed class RelationExpressionCheck(IReadOnlyList<(ParameterExpression Parameter, TableMetadata Table)> parameters) : ExpressionVisitor
    {
        public string? Problem { get; private set; }

        public List<FieldMetadata>[] Used { get; } = [.. parameters.Select(_ => new List<FieldMetadata>())];

        private static readonly MethodInfo[] TextMethods =
        [
            typeof(string).GetMethod(nameof(string.StartsWith), [typeof(string)])!,
            typeof(string).GetMethod(nameof(string.EndsWith), [typeof(string)])!,
            typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!,
        ];

        public override Expression? Visit(Expression? node)
        {
            if (Problem is not null || node is null) return node;
            if (node is not ConstantExpression && !UsesParameter(node) && !node.Type.IsByRefLike && node.NodeType != ExpressionType.Lambda)
            {
                try
                {
                    var value = Expression.Lambda<Func<object?>>(Expression.Convert(node, typeof(object))).Compile()();
                    return Expression.Constant(value, node.Type);
                }
                catch (Exception e)
                {
                    Problem = $"'{node}' could not be evaluated: {e.Message}";
                    return node;
                }
            }
            switch (node.NodeType)
            {
                case ExpressionType.AndAlso or ExpressionType.OrElse or ExpressionType.Not or ExpressionType.Equal or ExpressionType.NotEqual
                    or ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual
                    or ExpressionType.Convert or ExpressionType.Constant or ExpressionType.MemberAccess or ExpressionType.Call or ExpressionType.Parameter:
                    return base.Visit(node);
                default:
                    Problem = $"'{node}' ({node.NodeType}) is not allowed";
                    return node;
            }
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            var index = parameters.ToList().FindIndex(p => p.Parameter == node.Expression);
            if (index < 0)
            {
                Problem = $"'{node}' is not a field of the row or of the related table";
                return node;
            }
            var table = parameters[index].Table;
            var field = table.Fields.FirstOrDefault(f => f.Property.Name == node.Member.Name);
            if (field is null || !field.IsStored)
            {
                Problem = $"'{node.Member.Name}' is not a stored field of {table.ClrType.Name}";
                return node;
            }
            if (!Used[index].Contains(field)) Used[index].Add(field);
            return node;
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            Problem = "the whole row cannot be used, only its fields";
            return node;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (TextMethods.Contains(node.Method))
                return base.VisitMethodCall(node);
            // list.Contains(field): Enumerable.Contains, an instance Contains of a list, or the span overload.
            if (node.Method.Name == nameof(Enumerable.Contains))
            {
                var (source, item) = node.Object is not null ? (node.Object, node.Arguments[0]) : (node.Arguments[0], node.Arguments[^1]);
                if (source is MethodCallExpression { Method.Name: "op_Implicit" } implicitSpan) source = implicitSpan.Arguments[0];
                if (UsesParameter(source))
                {
                    Problem = $"'{node}' must look a field up in a constant list";
                    return node;
                }
                var list = Visit(source) as ConstantExpression;
                var itemType = item.Type;
                if (list?.Value is not System.Collections.IEnumerable values)
                {
                    Problem = $"'{node}' must look a field up in a constant list";
                    return node;
                }
                var array = Array.CreateInstance(itemType, values.Cast<object?>().Count());
                var i = 0;
                foreach (var value in values) array.SetValue(value, i++);
                var contains = typeof(Enumerable).GetMethods().First(m => m.Name == nameof(Enumerable.Contains) && m.GetParameters().Length == 2).MakeGenericMethod(itemType);
                return Expression.Call(contains, Expression.Constant(array), Visit(item)!);
            }
            Problem = $"'{node.Method.Name}' is not allowed; use comparisons, Contains on a constant list, or StartsWith/EndsWith/Contains on text";
            return node;
        }

        private bool UsesParameter(Expression node)
        {
            var finder = new ParameterFinder();
            finder.Visit(node);
            return finder.Found;
        }

        private sealed class ParameterFinder : ExpressionVisitor
        {
            public bool Found { get; private set; }

            protected override Expression VisitParameter(ParameterExpression node)
            {
                Found = true;
                return node;
            }

            protected override Expression VisitLambda<T>(Expression<T> node) => node;
        }
    }

    private sealed class ParameterSwap(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}
