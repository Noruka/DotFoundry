using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Data.Querying;

/// <summary>
/// Comprueba que la expresión de cada computed <c>Sql</c> se traduce a SQL (<c>DF0152</c>; 03/12/2026): genera la consulta que
/// trae el campo con la fila, sin conectarse a la base de datos. Lo usa la validación de un paquete.
/// </summary>
public static class ComputedChecks
{
    public const string Untranslatable = "DF0152";

    /// <summary>Un mensaje por computed <c>Sql</c> de las tablas que admite <paramref name="tables"/> que EF Core no traduce.</summary>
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
                    // Ordenar exige traducirlo (una proyección final se evaluaría en el cliente sin avisar).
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
