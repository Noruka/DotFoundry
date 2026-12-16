using System.Reflection;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>Search groups declared by extensions (<see cref="UsageCategoryDefinition"/>). Code <c>DF0460</c>.</summary>
public static partial class MetadataCompiler
{
    private static Dictionary<Type, UsageCategoryMetadata> CompileUsageCategories(IEnumerable<ExtensionMetadata> extensions, Dictionary<string, Assembly> typeNames, List<MetadataError> errors)
    {
        var categories = new Dictionary<Type, UsageCategoryMetadata>();
        foreach (var extension in extensions)
        {
            foreach (var type in SafeTypes(extension.Assembly).Where(t => t is { IsClass: true, IsAbstract: false } && t.IsSubclassOf(typeof(UsageCategoryDefinition))))
            {
                if (!RegisterTypeName(type, extension.Assembly, typeNames, errors)) continue;
                var caption = type.GetCustomAttribute<CaptionAttribute>()?.Key ?? ExtensibleEnums.Words(type.Name);
                categories[type] = new UsageCategoryMetadata(type, caption, extension);
            }
        }
        return categories;
    }

    /// <summary>The search group a page or report names with <c>typeof(…)</c>, or null (with <c>DF0460</c> if it is not valid).</summary>
    private static UsageCategoryMetadata? ResolveUsageCategory(Type? type, string owner, string? where, Dictionary<Type, UsageCategoryMetadata> categories, List<MetadataError> errors)
    {
        if (type is null) return null;
        if (categories.TryGetValue(type, out var category)) return category;
        var reason = !type.IsSubclassOf(typeof(UsageCategoryDefinition)) ? $"does not derive from {nameof(UsageCategoryDefinition)}"
            : type.IsAbstract ? "is abstract"
            : "is not declared in an installed extension";
        errors.Add(new(MetadataErrorCodes.InvalidUsageCategory, $"{owner} uses {type.FullName} as its usage category, but that type {reason}. Declare the category as 'public sealed class {type.Name} : {nameof(UsageCategoryDefinition)};' in an extension, or use a built-in UsageCategory.", where));
        return null;
    }
}
