using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Data;

/// <summary>
/// The relations the framework checks: conditional ones (<c>When</c>), those to a field that is not unique (no foreign
/// key), and the <c>Where</c> of any relation. Picks the relation that applies to a row, provides the query of selectable
/// rows and checks the value on validate and on save; on delete, prevents orphaning a row that such a relation references.
/// </summary>
public static class RelationChecks
{
    /// <summary>
    /// The field relation that applies to that row: the simple one, the first conditional one whose <c>When</c> holds, the
    /// "otherwise" one, or null (no relation: the field accepts any value). <paramref name="row"/> is the row holding the field
    /// (the companion, if the field belongs to a table extension).
    /// </summary>
    public static TableRelationMetadata? RelationFor(FieldMetadata field, TableEntity? row)
    {
        if (field.Relation is not null || field.Relations.Count == 0) return field.Relation;
        if (row is null) return null;
        return field.Relations.FirstOrDefault(r => Applies(r, row));
    }

    /// <summary>Whether the relation's <c>When</c> holds for the row.</summary>
    public static bool Applies(TableRelationMetadata relation, TableEntity row) => relation.WhenTest?.Invoke(row) ?? true;

    /// <summary>
    /// The simple parts of the relation's <c>Where</c> as list filters, with the row's values (a row field that is empty
    /// matches an empty field). These are the filters the dropdown and the "Select from full list" dialog add, and the
    /// defaults of a row created from there; <see cref="TargetCondition"/> carries the rest.
    /// </summary>
    public static IReadOnlyList<ListFilter> TargetFilters(TableRelationMetadata relation, TableEntity? row)
    {
        if (relation.Filters.Count == 0) return [];
        return [.. relation.Filters.Select(c =>
        {
            var property = c.Field.Property.Name;
            if (c.From is not null)
                return c.From.GetValue(row ?? throw new ArgumentNullException(nameof(row))) is { } value and not ""
                    ? new ListFilter(property, ListOperator.Equals, value)
                    : new ListFilter(property, ListOperator.IsEmpty);
            return (c.Operator, c.Value) switch
            {
                (ExpressionType.Equal, null) => new ListFilter(property, ListOperator.IsEmpty),
                (ExpressionType.NotEqual, null) => new ListFilter(property, ListOperator.IsNotEmpty),
                (ExpressionType.Equal, true) => new ListFilter(property, ListOperator.IsTrue),
                (ExpressionType.Equal, false) => new ListFilter(property, ListOperator.IsFalse),
                (ExpressionType.Equal, var value) => new ListFilter(property, ListOperator.Equals, value),
                (ExpressionType.NotEqual, var value) => new ListFilter(property, ListOperator.NotEquals, value),
                (ExpressionType.LessThan, var value) => new ListFilter(property, ListOperator.LessThan, value),
                (ExpressionType.LessThanOrEqual, var value) => new ListFilter(property, ListOperator.LessOrEqual, value),
                (ExpressionType.GreaterThan, var value) => new ListFilter(property, ListOperator.GreaterThan, value),
                (_, var value) => new ListFilter(property, ListOperator.GreaterOrEqual, value),
            };
        })];
    }

    /// <summary>
    /// The parts of the relation's <c>Where</c> that are not simple comparisons (<c>||</c>, <c>Contains</c>…), over the
    /// related table, with the row's values; null if there are none. It goes in <see cref="ListQuery.Condition"/>.
    /// </summary>
    public static ListCondition? TargetCondition(TableRelationMetadata relation, TableEntity? row)
    {
        if (relation.Residual is not { } residual) return null;
        var body = new RowValues(residual.Parameters[0], row).Visit(residual.Body);
        return (entity, _) => new Swap(residual.Parameters[1], entity).Visit(body);
    }

    /// <summary>The relation's <c>Where</c> as text, for messages ("Account No.=C0001, Blocked=No").</summary>
    public static string Describe(TableRelationMetadata relation, TableEntity? row)
    {
        var parts = relation.Filters.Select(c =>
        {
            var symbol = c.Operator switch
            {
                ExpressionType.Equal => "=", ExpressionType.NotEqual => "<>", ExpressionType.LessThan => "<",
                ExpressionType.LessThanOrEqual => "<=", ExpressionType.GreaterThan => ">", _ => ">=",
            };
            var value = c.From is null ? c.Value : row is null ? $"FIELD({c.From.Property.Name})" : c.From.GetValue(row);
            return $"{c.Field.Caption}{symbol}{Text(value)}";
        }).ToList();
        if (relation.Residual is { } residual)
            parts.Add(Readable(residual.Body, residual.Parameters[0], residual.Parameters[1], relation, row));
        return string.Join(", ", parts);
    }

    private static string Text(object? value) => value switch
    {
        null => "''",
        bool b => b ? "Yes" : "No",
        IExtensibleEnum e => e.Name,
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
    };

    /// <summary>
    /// Why the value is not valid for the row's active relation, or null if it is (or there is no relation to check). Looks
    /// up the database with <paramref name="context"/> (untracked, in the row's company if both tables are per-company).
    /// </summary>
    public static async Task<string?> ProblemAsync(PlatformDbContext context, FieldMetadata field, TableEntity row, object? value, CancellationToken cancellationToken = default)
    {
        if (value is null or "") return null;
        var relation = RelationFor(field, row);
        if (relation is null || !relation.IsChecked) return null;
        var key = new ListFilter(relation.Field.Property.Name, ListOperator.Equals, value);
        var company = CompanyOf(field.Owner, relation.Table, row);
        if (await ExistsAsync(context, relation.Table, [key, .. TargetFilters(relation, row)], TargetCondition(relation, row), company, cancellationToken))
            return null;
        if ((relation.Filters.Count > 0 || relation.Residual is not null) && await ExistsAsync(context, relation.Table, [key], null, company, cancellationToken))
            return T("{0} '{1}' does not meet the filter {2}.", relation.Table.Caption, value, Describe(relation, row));
        return T("'{0}' does not exist in {1}.", value, relation.Table.Caption);
    }

    /// <summary>The company to search in: the row's if both tables are per-company; otherwise none.</summary>
    private static string? CompanyOf(TableMetadata source, TableMetadata target, TableEntity row)
        => (source.Extends ?? source).DataPerCompany && target.DataPerCompany && row.CompanyName.Length > 0 ? row.CompanyName : null;

    private static async Task<bool> ExistsAsync(PlatformDbContext context, TableMetadata table, IReadOnlyList<ListFilter> filters, ListCondition? condition, string? company, CancellationToken cancellationToken)
    {
        if (company is not null) filters = [.. filters, new ListFilter(nameof(TableEntity.CompanyName), ListOperator.Equals, company)];
        var query = TableQuery.Where(context.Query(table), table, filters, DateTimeOffset.UtcNow);
        query = TableQuery.Restrict(query, table, new ListQuery { Condition = condition });
        return await ((IQueryable<TableEntity>)query).AnyAsync(cancellationToken);
    }

    /// <summary>
    /// Before writing: the fields of new or modified rows with framework-checked relations (only if the field or something
    /// its relation depends on changes); the deleted rows such a relation still references; and the modified rows whose
    /// referenced value (a field that is not their key) changes.
    /// </summary>
    internal static async Task BeforeSaveAsync(PlatformDbContext context, CancellationToken cancellationToken)
    {
        foreach (var entry in context.ChangeTracker.Entries<TableEntity>().ToList())
        {
            if (context.Metadata.FindTable(entry.Entity.GetType()) is not { } table) continue;
            if (entry.State is EntityState.Added or EntityState.Modified && table.CheckedRelations.Count > 0)
            {
                foreach (var field in table.CheckedRelations)
                {
                    if (entry.State == EntityState.Modified && !Changed(entry, field)) continue;
                    if (await ProblemAsync(context, field, entry.Entity, field.GetValue(entry.Entity), cancellationToken) is { } problem)
                        throw new FieldValidationException(field.Key, problem);
                }
            }
            if (entry.State is EntityState.Deleted or EntityState.Modified && table.ConditionalReferences.Count > 0)
                await CheckReferencedAsync(context, table, entry, cancellationToken);
        }
    }

    /// <summary>Whether the field, a field in its <c>When</c>, or a row field in its <c>Where</c> changes.</summary>
    private static bool Changed(EntityEntry<TableEntity> entry, FieldMetadata field)
    {
        var watched = field.Relations.SelectMany(r => r.WhenFields.Concat(r.WhereFields)).Prepend(field).Distinct();
        return watched.Any(f => !Equals(entry.Property(f.Property.Name).OriginalValue, entry.Property(f.Property.Name).CurrentValue));
    }

    /// <summary>
    /// A row being deleted, or whose referenced value changes, that a relation without a foreign key still references:
    /// blocked, as <c>Restrict</c> does. Renaming a key goes through <c>RenameAsync</c>, which carries the references.
    /// If the target is not unique, another row with the same value keeps the references valid.
    /// </summary>
    private static async Task CheckReferencedAsync(PlatformDbContext context, TableMetadata table, EntityEntry<TableEntity> entry, CancellationToken cancellationToken)
    {
        foreach (var reference in table.ConditionalReferences.Where(r => r.Relation.ChecksDelete))
        {
            var name = reference.Relation.Field.Property.Name;
            var value = entry.Property(name).OriginalValue;
            if (value is null or "") continue;
            if (entry.State == EntityState.Modified && (reference.Relation.Field.IsKey || Equals(value, entry.Property(name).CurrentValue))) continue;
            if (!reference.Relation.IsUnique && await OtherWithValueAsync(context, table, reference.Relation.Field, value, entry.Entity, cancellationToken)) continue;
            if (Referencing(context, reference, value, entry.Entity, Originals(entry)) is { } referencing && await referencing.AnyAsync(cancellationToken))
                throw new PlatformException(T("The row cannot be deleted because {0} rows still refer to it ({1}).", (reference.Source.Extends ?? reference.Source).Caption, reference.Field.Caption));
        }
    }

    private static Func<FieldMetadata, object?> Originals(EntityEntry<TableEntity> entry) => f => entry.Property(f.Property.Name).OriginalValue;

    private static async Task<bool> OtherWithValueAsync(PlatformDbContext context, TableMetadata table, FieldMetadata field, object value, TableEntity row, CancellationToken cancellationToken)
    {
        List<ListFilter> filters = [new(field.Property.Name, ListOperator.Equals, value), new(nameof(TableEntity.SystemId), ListOperator.NotEquals, row.SystemId)];
        if (table.DataPerCompany && row.CompanyName.Length > 0) filters.Add(new ListFilter(nameof(TableEntity.CompanyName), ListOperator.Equals, row.CompanyName));
        return await ((IQueryable<TableEntity>)TableQuery.Where(context.Query(table), table, filters, DateTimeOffset.UtcNow)).AnyAsync(cancellationToken);
    }

    /// <summary>
    /// The rows of <see cref="RelationReference.Source"/> pointing to the row with that value through the relation: their
    /// field equals <paramref name="value"/>, the rest of the target's key matches (<see cref="TableRelationMetadata.KeyFields"/>,
    /// values from <paramref name="targetValue"/> or the target row) and their <c>When</c> holds, in the row's company between
    /// per-company tables. Null if the relation applies to none of them (an earlier relation has no <c>When</c>).
    /// </summary>
    public static IQueryable<TableEntity>? Referencing(PlatformDbContext context, RelationReference reference, object value, TableEntity target, Func<FieldMetadata, object?>? targetValue = null)
    {
        var relations = reference.Field.Relations;
        var index = relations.ToList().IndexOf(reference.Relation);
        var source = reference.Source;
        var filters = new List<ListFilter> { new(reference.Field.Property.Name, ListOperator.Equals, value) };
        foreach (var (row, key) in reference.Relation.KeyFields)
            filters.Add(new ListFilter(row.Property.Name, ListOperator.Equals, targetValue is null ? key.GetValue(target) : targetValue(key)));
        if ((source.Extends ?? source).DataPerCompany && reference.Relation.Table.DataPerCompany && target.CompanyName.Length > 0)
            filters.Add(new ListFilter(nameof(TableEntity.CompanyName), ListOperator.Equals, target.CompanyName));
        var query = (IQueryable<TableEntity>)TableQuery.Where(context.Query(source), source, filters, DateTimeOffset.UtcNow);
        // It only applies to a row whose When holds and where no earlier relation's When holds.
        if (reference.Relation.When is { } when)
            query = Filter(query, source, when.Parameters[0], when.Body);
        for (var i = 0; i < index; i++)
        {
            if (relations[i].When is not { } earlier) return null;
            query = Filter(query, source, earlier.Parameters[0], Expression.Not(earlier.Body));
        }
        return query;
    }

    private static IQueryable<TableEntity> Filter(IQueryable<TableEntity> query, TableMetadata source, ParameterExpression row, Expression body)
    {
        var parameter = Expression.Parameter(source.ClrType, "x");
        var lambda = Expression.Lambda(new Swap(row, row.Type == source.ClrType ? parameter : Expression.Convert(parameter, row.Type)).Visit(body), parameter);
        return (IQueryable<TableEntity>)query.Provider.CreateQuery(Expression.Call(typeof(Queryable), nameof(Queryable.Where), [source.ClrType], query.Expression, Expression.Quote(lambda)));
    }

    /// <summary>Replaces a parameter with another expression.</summary>
    private sealed class Swap(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }

    /// <summary>Replaces the row's fields with their values (constants), so the condition only reads the related table.</summary>
    private sealed class RowValues(ParameterExpression row, TableEntity? entity) : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression != row || node.Member is not System.Reflection.PropertyInfo property) return base.VisitMember(node);
            return Expression.Constant(entity is null ? null : property.GetValue(entity), node.Type);
        }
    }

    /// <summary>A residual condition as text: related fields by caption, row fields by their value.</summary>
    private static string Readable(Expression node, ParameterExpression row, ParameterExpression target, TableRelationMetadata relation, TableEntity? entity)
    {
        string Text(Expression e) => Readable(e, row, target, relation, entity);
        return node switch
        {
            BinaryExpression { NodeType: ExpressionType.AndAlso } b => $"{Text(b.Left)} and {Text(b.Right)}",
            BinaryExpression { NodeType: ExpressionType.OrElse } b => $"({Text(b.Left)} or {Text(b.Right)})",
            BinaryExpression b => $"{Text(b.Left)}{b.NodeType switch
            {
                ExpressionType.Equal => "=", ExpressionType.NotEqual => "<>", ExpressionType.LessThan => "<",
                ExpressionType.LessThanOrEqual => "<=", ExpressionType.GreaterThan => ">", _ => ">=",
            }}{Text(b.Right)}",
            UnaryExpression { NodeType: ExpressionType.Not } u => $"not {Text(u.Operand)}",
            UnaryExpression u => Text(u.Operand),
            MemberExpression m when m.Expression == target => relation.Table.FindField(m.Member.Name)?.Caption ?? m.Member.Name,
            MemberExpression m when m.Expression == row => entity is null || m.Member is not System.Reflection.PropertyInfo property
                ? $"FIELD({m.Member.Name})" : RelationChecks.Text(property.GetValue(entity)),
            MethodCallExpression { Method.Name: nameof(Enumerable.Contains), Arguments.Count: 2 } c when c.Object is null
                => $"{Text(c.Arguments[1])} in ({(c.Arguments[0] is ConstantExpression { Value: System.Collections.IEnumerable values }
                    ? string.Join(", ", values.Cast<object?>().Select(RelationChecks.Text)) : Text(c.Arguments[0]))})",
            MethodCallExpression c when c.Object is not null && c.Arguments.Count == 1
                => $"{Text(c.Object)} {c.Method.Name switch { "StartsWith" => "starts with", "EndsWith" => "ends with", _ => "contains" }} {Text(c.Arguments[0])}",
            ConstantExpression c => RelationChecks.Text(c.Value),
            _ => node.ToString(),
        };
    }
}
