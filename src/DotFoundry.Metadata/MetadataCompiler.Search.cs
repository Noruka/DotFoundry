using System.Reflection;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>
/// List search box, drill-down of calculated fields and lookup with the full list.
/// Codes <c>DF0140</c>–<c>DF0142</c>.
/// </summary>
public static partial class MetadataCompiler
{
    /// <summary><c>SearchIn</c>: only fields of the page's table that the search box can search (<c>DF0140</c>).</summary>
    private static void ValidateSearch(PageMetadata page, List<MetadataError> errors)
    {
        if (page.Layout.SearchIn is not { } fields)
            return;
        foreach (var property in fields)
        {
            var field = page.Table.FindField(property);
            if (field is null)
                errors.Add(new(MetadataErrorCodes.InvalidSearchField, $"Page '{page.ClrType.Name}' searches in '{property.DeclaringType?.Name}.{property.Name}', which is not a field of {page.Table.ClrType.Name}.", page.Name));
            else if (!field.IsSearchable)
                errors.Add(new(MetadataErrorCodes.InvalidSearchField, $"Page '{page.ClrType.Name}' searches in '{field.Key}', which cannot be searched: only stored text, number, date, yes/no and enum fields can (not calculated, [Media], JSON or page variables).", page.Name));
        }
    }

    /// <summary><c>[Table(DrillDownPage/LookupPage = …)]</c>: a list of that same table (<c>DF0141</c>, <c>DF0142</c>).</summary>
    private static void ValidateTablePages(IEnumerable<TableMetadata> tables, IReadOnlyDictionary<Type, PageMetadata> pagesByType, List<MetadataError> errors)
    {
        foreach (var table in tables)
        {
            if (table.ClrType.GetCustomAttribute<TableAttribute>() is not { } attribute)
                continue;
            Check(attribute.DrillDownPage, nameof(TableAttribute.DrillDownPage), MetadataErrorCodes.InvalidDrillDownPage);
            Check(attribute.LookupPage, nameof(TableAttribute.LookupPage), MetadataErrorCodes.InvalidLookupPage);

            void Check(Type? type, string property, string code)
            {
                if (type is null)
                    return;
                if (!pagesByType.TryGetValue(type, out var page) || page.Kind != PageKind.List || page.Table != table)
                    errors.Add(new(code, $"{property} of table {table.ClrType.Name} must be a ListPage<{table.ClrType.Name}>; '{type.Name}' is not.", table.ClrType.FullName));
            }
        }
    }
}
