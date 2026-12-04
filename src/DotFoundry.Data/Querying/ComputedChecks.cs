using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Data.Querying;

/// <summary>
/// Checks that the expression of each <c>Sql</c> computed field translates to SQL (<c>DF0152</c>): generates the query that
/// loads the field with the row, without connecting to the database. Used by package validation.
/// </summary>
public static class ComputedChecks
{
    public const string Untranslatable = "DF0152";

    /// <summary>One message per <c>Sql</c> computed field, in the tables <paramref name="tables"/> accepts, that EF Core cannot translate.</summary>
    public static IReadOnlyList<string> Check(MetadataModel model, Func<TableMetadata, bool> tables)
    {
        var options = new DbContextOptionsBuilder<PlatformDbContext>()
            .UseNpgsql("Host=localhost")
            .ReplaceService<IModelCacheKeyFactory, FingerprintModelCacheKeyFactory>()
            .EnableServiceProviderCaching(false)
            .Options;
        using var context = new PlatformDbContext(options, new MetadataModelProvider(model));
        var errors = new List<string>();
        foreach (var table in model.Tables.Where(t => t.IsStored && tables(t)))
        {
            foreach (var field in table.Fields.Where(f => f.Computed?.Kind == ComputedKind.Sql))
            {
                try
                {
                    var row = Expression.Parameter(table.ClrType, "e");
                    // Ordering forces translation (a final projection would be silently evaluated on the client).
                    var value = FlowFields.Build(field, row, context.Query);
                    var source = context.Query(table);
                    var query = source.Provider.CreateQuery(Expression.Call(OrderBy.MakeGenericMethod(table.ClrType, value.Type),
                        source.Expression, Expression.Quote(Expression.Lambda(value, row))));
                    query.ToQueryString();
                }
                catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException or ListQueryException)
                {
                    errors.Add($"{Untranslatable} The Sql of computed field '{table.ClrType.Name}.{field.Property.Name}' cannot be translated to SQL: {FirstLine(e.Message)} Use .Value or .ValueAsync for it.");
                }
            }
        }
        return errors;
    }

    private static string FirstLine(string message) => message.Split('\n')[0].Trim();

    private static readonly MethodInfo OrderBy = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.OrderBy) && m.GetParameters().Length == 2);
}
