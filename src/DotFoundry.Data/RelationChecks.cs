using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Data;

/// <summary>
/// The relations the framework checks: conditional ones (<c>When</c>), which have no foreign key, and
/// the <c>Filter</c> of any relation. Picks the relation that applies to a row, provides the query of selectable rows
/// and checks the value on validate and on save; on delete, prevents orphaning a row that a conditional relation
/// references.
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
        return field.Relations.FirstOrDefault(r => Applies(r, field.Owner, row));
    }

    /// <summary>Whether the relation's <c>When</c> holds for the row (with the same filter syntax as lists).</summary>
    public static bool Applies(TableRelationMetadata relation, TableMetadata table, TableEntity row)
    {
        if (relation.When.Count == 0) return true;
        var rows = Array.CreateInstance(row.GetType(), 1);
        rows.SetValue(row, 0);
        var filters = relation.When.Select(c => ListFilter.Of(c.Field.Property.Name, c.Filter!));
        return TableQuery.Where(rows.AsQueryable(), table, filters, DateTimeOffset.UtcNow).Cast<object>().Any();
    }

    /// <summary>
    /// The rows of the related table that can be picked for that row: those in the relation's <c>Filter</c>, with the
    /// <c>FIELD(...)</c> values taken from <paramref name="row"/>. These are the filters the dropdown adds to its search.
    /// </summary>
    public static IReadOnlyList<ListFilter> TargetFilters(TableRelationMetadata relation, TableEntity? row)
    {
        if (relation.Filters.Count == 0) return [];
        return [.. relation.Filters.Select(c => c.From is null
            ? ListFilter.Of(c.Field.Property.Name, c.Filter!)
            : c.From.GetValue(row ?? throw new ArgumentNullException(nameof(row))) is { } value and not ""
                ? new ListFilter(c.Field.Property.Name, ListOperator.Equals, value)
                : new ListFilter(c.Field.Property.Name, ListOperator.IsEmpty))];
    }

    /// <summary>The relation filters as text, for messages ("Account No.=C0001, Blocked=No").</summary>
    public static string Describe(TableRelationMetadata relation, TableEntity? row)
        => string.Join(", ", relation.Filters.Select(c => $"{c.Field.Caption}={(c.From is null ? c.Filter : row is null ? $"FIELD({c.From.Property.Name})" : c.From.GetValue(row))}"));

    /// <summary>
    /// Why the value is not valid for the row's active relation, or null if it is (or there is no relation to check). Looks
    /// up the database with <paramref name="context"/> (untracked, in the row's company if both tables are per-company).
    /// </summary>
    public static async Task<string?> ProblemAsync(PlatformDbContext context, FieldMetadata field, TableEntity row, object? value, CancellationToken cancellationToken = default)
    {
        if (value is null or "") return null;
        var relation = RelationFor(field, row);
        if (relation is null || relation.Table.IsVirtual) return null;
        // A simple relation without a filter is checked by its foreign key.
        if (relation.HasForeignKey && relation.Filters.Count == 0) return null;
        var key = new ListFilter(relation.Field.Property.Name, ListOperator.Equals, value);
        if (await ExistsAsync(context, relation.Table, [key, .. TargetFilters(relation, row)], CompanyOf(field.Owner, relation.Table, row), cancellationToken))
            return null;
        if (relation.Filters.Count > 0 && await ExistsAsync(context, relation.Table, [key], CompanyOf(field.Owner, relation.Table, row), cancellationToken))
            return T("{0} '{1}' does not meet the filter {2}.", relation.Table.Caption, value, Describe(relation, row));
        return T("'{0}' does not exist in {1}.", value, relation.Table.Caption);
    }

    /// <summary>The company to search in: the row's if both tables are per-company; otherwise none.</summary>
    private static string? CompanyOf(TableMetadata source, TableMetadata target, TableEntity row)
        => source.DataPerCompany && target.DataPerCompany && row.CompanyName.Length > 0 ? row.CompanyName : null;

    private static async Task<bool> ExistsAsync(PlatformDbContext context, TableMetadata table, IReadOnlyList<ListFilter> filters, string? company, CancellationToken cancellationToken)
    {
        if (company is not null) filters = [.. filters, new ListFilter(nameof(TableEntity.CompanyName), ListOperator.Equals, company)];
        var query = (IQueryable<TableEntity>)TableQuery.Where(context.Query(table), table, filters, DateTimeOffset.UtcNow);
        return await query.AnyAsync(cancellationToken);
    }

    /// <summary>
    /// Before writing: the fields of new or modified rows with framework-checked relations (only if the field or something
    /// its relation depends on changes), and the deleted rows a conditional relation still references.
    /// </summary>
    internal static async Task BeforeSaveAsync(PlatformDbContext context, CancellationToken cancellationToken)
    {
        foreach (var entry in context.ChangeTracker.Entries<TableEntity>().ToList())
        {
            if (context.Metadata.FindTable(entry.Entity.GetType()) is not { } table) continue;
            switch (entry.State)
            {
                case EntityState.Added or EntityState.Modified when table.CheckedRelations.Count > 0:
                    foreach (var field in table.CheckedRelations)
                    {
                        if (entry.State == EntityState.Modified && !Changed(entry, field)) continue;
                        if (await ProblemAsync(context, field, entry.Entity, field.GetValue(entry.Entity), cancellationToken) is { } problem)
                            throw new FieldValidationException(field.Key, problem);
                    }
                    break;
                case EntityState.Deleted when table.ConditionalReferences.Count > 0:
                    await CheckDeleteAsync(context, table, entry, cancellationToken);
                    break;
            }
        }
    }

    /// <summary>Whether the field, a field in its <c>When</c>, or one of the <c>FIELD(...)</c> in its filters changes.</summary>
    private static bool Changed(EntityEntry<TableEntity> entry, FieldMetadata field)
    {
        var watched = field.Relations.SelectMany(r => r.When.Select(c => c.Field).Concat(r.Filters.Where(c => c.From is not null).Select(c => c.From!))).Prepend(field).Distinct();
        return watched.Any(f => !Equals(entry.Property(f.Property.Name).OriginalValue, entry.Property(f.Property.Name).CurrentValue));
    }

    /// <summary>A row being deleted that some conditional relation references: blocked, as <c>Restrict</c> does.</summary>
    private static async Task CheckDeleteAsync(PlatformDbContext context, TableMetadata table, EntityEntry<TableEntity> entry, CancellationToken cancellationToken)
    {
        foreach (var reference in table.ConditionalReferences)
        {
            var value = entry.Property(reference.Relation.Field.Property.Name).OriginalValue;
            if (value is null or "") continue;
            if (Referencing(context, reference, value, entry.Entity) is { } referencing && await referencing.AnyAsync(cancellationToken))
                throw new PlatformException(T("The row cannot be deleted because {0} rows still refer to it ({1}).", (reference.Source.Extends ?? reference.Source).Caption, reference.Field.Caption));
        }
    }

    /// <summary>
    /// The rows of <see cref="RelationReference.Source"/> pointing to the row with that value through the conditional
    /// relation: their field equals <paramref name="value"/> and their <c>When</c> holds (in the row's company, between per-company tables).
    /// Null if the relation applies to none of them (an earlier relation has no <c>When</c>).
    /// </summary>
    public static IQueryable<TableEntity>? Referencing(PlatformDbContext context, RelationReference reference, object value, TableEntity target)
    {
        var relations = reference.Field.Relations;
        var index = relations.ToList().IndexOf(reference.Relation);
        // It only applies to a row if no earlier relation holds: the earlier ones exclude their When.
        var filters = new List<ListFilter> { new(reference.Field.Property.Name, ListOperator.Equals, value) };
        filters.AddRange(reference.Relation.When.Select(c => ListFilter.Of(c.Field.Property.Name, c.Filter!)));
        if (reference.Source.DataPerCompany && reference.Relation.Table.DataPerCompany && target.CompanyName.Length > 0)
            filters.Add(new ListFilter(nameof(TableEntity.CompanyName), ListOperator.Equals, target.CompanyName));
        var query = (IQueryable<TableEntity>)TableQuery.Where(context.Query(reference.Source), reference.Source, filters, DateTimeOffset.UtcNow);
        for (var i = 0; i < index; i++)
        {
            var earlier = relations[i];
            if (earlier.When.Count == 0) return null;
            // "The earlier When does not hold": one of its conditions fails (the list Where has no NOT for a group).
            query = (IQueryable<TableEntity>)query.Provider.CreateQuery(System.Linq.Expressions.Expression.Call(typeof(Queryable), nameof(Queryable.Where), [reference.Source.ClrType],
                query.Expression, System.Linq.Expressions.Expression.Quote(Not(reference.Source, earlier))));
        }
        return query;
    }

    /// <summary><c>x => !(c1 &amp;&amp; c2 …)</c> with the conditions of the relation's <c>When</c>, over the table type.</summary>
    private static System.Linq.Expressions.LambdaExpression Not(TableMetadata table, TableRelationMetadata relation)
    {
        var parameter = System.Linq.Expressions.Expression.Parameter(table.ClrType, "x");
        System.Linq.Expressions.Expression? all = null;
        foreach (var condition in relation.When)
        {
            var (value, type) = TableQuery.Target(table, condition.Field.Property.Name, parameter, null);
            var test = TableQuery.Condition(value, type, ListFilter.Of(condition.Field.Property.Name, condition.Filter!), DateTimeOffset.UtcNow, values: condition.Field.Enum);
            all = all is null ? test : System.Linq.Expressions.Expression.AndAlso(all, test);
        }
        return System.Linq.Expressions.Expression.Lambda(System.Linq.Expressions.Expression.Not(all!), parameter);
    }
}
