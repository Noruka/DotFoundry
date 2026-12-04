using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Data;

/// <summary>
/// Las relaciones que comprueba el framework (03/12/2026): las condicionales (<c>When</c>), que no tienen clave foránea, y
/// el <c>Filter</c> de cualquier relación. Elige la relación que vale para una fila, da la consulta de las filas que se pueden
/// elegir y comprueba el valor al validar y al guardar; al borrar, impide dejar huérfana una fila que una relación
/// condicional referencia.
/// </summary>
public static class RelationChecks
{
    /// <summary>
    /// La relación del campo que vale para esa fila: la simple, la primera condicional cuyo <c>When</c> se cumple, la de «si no»
    /// o null (sin relación: el campo admite cualquier valor). <paramref name="row"/> es la fila que guarda el campo (la
    /// compañera, si el campo es de una extensión de tabla).
    /// </summary>
    public static TableRelationMetadata? RelationFor(FieldMetadata field, TableEntity? row)
    {
        if (field.Relation is not null || field.Relations.Count == 0) return field.Relation;
        if (row is null) return null;
        return field.Relations.FirstOrDefault(r => Applies(r, field.Owner, row));
    }

    /// <summary>Si el <c>When</c> de la relación se cumple para la fila (con la misma sintaxis de filtros que las listas).</summary>
    public static bool Applies(TableRelationMetadata relation, TableMetadata table, TableEntity row)
    {
        if (relation.When.Count == 0) return true;
        var rows = Array.CreateInstance(row.GetType(), 1);
        rows.SetValue(row, 0);
        var filters = relation.When.Select(c => ListFilter.Of(c.Field.Property.Name, c.Filter!));
        return TableQuery.Where(rows.AsQueryable(), table, filters, DateTimeOffset.UtcNow).Cast<object>().Any();
    }

    /// <summary>
    /// Las filas de la tabla relacionada que se pueden elegir para esa fila: las del <c>Filter</c> de la relación, con los
    /// <c>FIELD(...)</c> tomados de <paramref name="row"/>. Son los filtros que el desplegable añade a su búsqueda.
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

    /// <summary>El texto de los filtros de la relación, para los mensajes («Account No.=C0001, Blocked=No»).</summary>
    public static string Describe(TableRelationMetadata relation, TableEntity? row)
        => string.Join(", ", relation.Filters.Select(c => $"{c.Field.Caption}={(c.From is null ? c.Filter : row is null ? $"FIELD({c.From.Property.Name})" : c.From.GetValue(row))}"));

    /// <summary>
    /// Por qué el valor no vale para la relación activa de la fila, o null si vale (o no hay relación que comprobar). Busca en
    /// la base con <paramref name="context"/> (sin rastrear, en la empresa de la fila si las dos tablas son por empresa).
    /// </summary>
    public static async Task<string?> ProblemAsync(PlatformDbContext context, FieldMetadata field, TableEntity row, object? value, CancellationToken cancellationToken = default)
    {
        if (value is null or "") return null;
        var relation = RelationFor(field, row);
        if (relation is null || relation.Table.IsVirtual) return null;
        // Una relación simple sin filtro la comprueba su clave foránea.
        if (relation.HasForeignKey && relation.Filters.Count == 0) return null;
        var key = new ListFilter(relation.Field.Property.Name, ListOperator.Equals, value);
        if (await ExistsAsync(context, relation.Table, [key, .. TargetFilters(relation, row)], CompanyOf(field.Owner, relation.Table, row), cancellationToken))
            return null;
        if (relation.Filters.Count > 0 && await ExistsAsync(context, relation.Table, [key], CompanyOf(field.Owner, relation.Table, row), cancellationToken))
            return T("{0} '{1}' does not meet the filter {2}.", relation.Table.Caption, value, Describe(relation, row));
        return T("'{0}' does not exist in {1}.", value, relation.Table.Caption);
    }

    /// <summary>La empresa en la que se busca: la de la fila si las dos tablas son por empresa; si no, ninguna.</summary>
    private static string? CompanyOf(TableMetadata source, TableMetadata target, TableEntity row)
        => source.DataPerCompany && target.DataPerCompany && row.CompanyName.Length > 0 ? row.CompanyName : null;

    private static async Task<bool> ExistsAsync(PlatformDbContext context, TableMetadata table, IReadOnlyList<ListFilter> filters, string? company, CancellationToken cancellationToken)
    {
        if (company is not null) filters = [.. filters, new ListFilter(nameof(TableEntity.CompanyName), ListOperator.Equals, company)];
        var query = (IQueryable<TableEntity>)TableQuery.Where(context.Query(table), table, filters, DateTimeOffset.UtcNow);
        return await query.AnyAsync(cancellationToken);
    }

    /// <summary>
    /// Antes de escribir: los campos con relaciones comprobadas por el framework de las filas nuevas o cambiadas (solo si cambia
    /// el campo o algo de lo que depende su relación), y las filas borradas que una relación condicional aún referencia.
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

    /// <summary>Si cambia el campo, un campo de su <c>When</c> o uno de los <c>FIELD(...)</c> de sus filtros.</summary>
    private static bool Changed(EntityEntry<TableEntity> entry, FieldMetadata field)
    {
        var watched = field.Relations.SelectMany(r => r.When.Select(c => c.Field).Concat(r.Filters.Where(c => c.From is not null).Select(c => c.From!))).Prepend(field).Distinct();
        return watched.Any(f => !Equals(entry.Property(f.Property.Name).OriginalValue, entry.Property(f.Property.Name).CurrentValue));
    }

    /// <summary>Una fila que se borra y que alguna relación condicional referencia: se impide, como hace <c>Restrict</c>.</summary>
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
    /// Las filas de <see cref="RelationReference.Source"/> que apuntan a la fila con ese valor por la relación condicional: su
    /// campo vale <paramref name="value"/> y su <c>When</c> se cumple (en la empresa de la fila, entre tablas por empresa).
    /// Null si la relación no es la que vale para ninguna (hay una relación anterior sin <c>When</c>).
    /// </summary>
    public static IQueryable<TableEntity>? Referencing(PlatformDbContext context, RelationReference reference, object value, TableEntity target)
    {
        var relations = reference.Field.Relations;
        var index = relations.ToList().IndexOf(reference.Relation);
        // Solo vale para una fila si ninguna relación anterior se cumple: las anteriores excluyen sus When.
        var filters = new List<ListFilter> { new(reference.Field.Property.Name, ListOperator.Equals, value) };
        filters.AddRange(reference.Relation.When.Select(c => ListFilter.Of(c.Field.Property.Name, c.Filter!)));
        if (reference.Source.DataPerCompany && reference.Relation.Table.DataPerCompany && target.CompanyName.Length > 0)
            filters.Add(new ListFilter(nameof(TableEntity.CompanyName), ListOperator.Equals, target.CompanyName));
        var query = (IQueryable<TableEntity>)TableQuery.Where(context.Query(reference.Source), reference.Source, filters, DateTimeOffset.UtcNow);
        for (var i = 0; i < index; i++)
        {
            var earlier = relations[i];
            if (earlier.When.Count == 0) return null;
            // «No se cumple el When anterior»: alguna de sus condiciones falla (el Where de las listas no tiene NOT de un grupo).
            query = (IQueryable<TableEntity>)query.Provider.CreateQuery(System.Linq.Expressions.Expression.Call(typeof(Queryable), nameof(Queryable.Where), [reference.Source.ClrType],
                query.Expression, System.Linq.Expressions.Expression.Quote(Not(reference.Source, earlier))));
        }
        return query;
    }

    /// <summary><c>x => !(c1 &amp;&amp; c2 …)</c> con las condiciones del <c>When</c> de la relación, sobre el tipo de la tabla.</summary>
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
