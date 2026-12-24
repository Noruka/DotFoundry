using System.Reflection;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>
/// Walks the extension assemblies, validates the attributes and produces the <see cref="MetadataModel"/>. Runs at
/// startup and every time an extension is installed; package validation uses it to reject a package before
/// loading it into the tenant.
/// </summary>
public static partial class MetadataCompiler
{
    /// <summary>Fields provided by <see cref="TableEntity"/>, with their fixed ids.</summary>
    /// <summary>Physical name of the company field in per-company tables (<see cref="TableAttribute.DataPerCompany"/>).</summary>
    public const string CompanyFieldName = "company_name";

    /// <summary>Maximum length of a company name.</summary>
    public const int CompanyNameMaxLength = 30;

    public static MetadataModel Compile(params IEnumerable<Assembly> assemblies)
    {
        var errors = new List<MetadataError>();
        var warnings = new List<MetadataError>();
        var extensions = new List<ExtensionMetadata>();
        var tables = new List<TableMetadata>();
        var tablesByType = new Dictionary<Type, TableMetadata>();
        var typeNames = new Dictionary<string, Type>(StringComparer.Ordinal);

        // Extensions in dependency order (and by name among independent ones), so services are registered,
        // subscribers run and table and page extensions merge in a stable order.
        var ordered = OrderByDependencies(assemblies.Distinct().OrderBy(a => a.GetName().Name, StringComparer.Ordinal).ToList(), errors);
        var removedTables = CompileTables(ordered, extensions, tables, tablesByType, typeNames, errors);

        ValidateDependencies(extensions, errors);
        var usageCategories = CompileUsageCategories(extensions, typeNames, errors);
        var fileStores = CompileFileStores(extensions, typeNames, errors);

        // Table extensions, once all tables exist: each one is a companion table of the table it extends.
        CompileTableExtensions(extensions, tables, tablesByType, typeNames, errors);

        // Enums, once all tables and extensions exist: an ExtensibleEnum carries the values the other installed
        // extensions add, and the filters that follow already refer to them.
        var enums = CompileEnums(extensions, tables, errors);

        // Relations and calculated fields are resolved once all tables exist, because they can point to
        // a table of another extension (one this one depends on).
        ResolveFields(tables, tablesByType, errors, warnings);

        // Queries, once all tables exist with their relations and calculated fields: each one is the read-only
        // table of its row, and pages and widgets use it like any other.
        CompileQueries(extensions, tables, tablesByType, typeNames, errors);

        // Pages are compiled afterwards so they can reference tables of another extension.
        var pages = CompilePages(extensions, tablesByType, typeNames, usageCategories, errors);
        ValidatePages(extensions, tables, pages, errors);
        // API pages, also at the end: their parts are other API pages and their actions are already compiled.
        pages = CompileApis(pages, errors);

        // Reports, once all tables exist; then the ones each page places with [PageReport].
        var reports = CompileReports(extensions, tablesByType, typeNames, usageCategories, errors);
        pages = CompilePageReports(pages, reports, errors);

        foreach (var group in tables.GroupBy(t => (t.Schema, t.Name)).Where(g => g.Count() > 1))
            errors.Add(new(MetadataErrorCodes.DuplicateTableId, $"Table name '{group.Key.Schema}.{group.Key.Name}' is declared by {string.Join(", ", group.Select(t => t.ClrType.FullName))}."));

        // Widgets and Role Centers go last: a Role Center can place widgets from another extension.
        var widgets = CompileWidgets(extensions, tablesByType, typeNames, errors);
        var roleCenters = CompileRoleCenters(extensions, widgets, typeNames, errors);
        var extensibility = CompileExtensibility(extensions, tablesByType, pages, reports, removedTables, errors);

        ValidateVirtualTables(tables, pages, widgets, errors);
        ValidateIcons(extensions, pages, widgets, errors);
        AssignEnums(pages, enums);

        if (errors.Count > 0)
            throw new MetadataException(errors);

        var model = new MetadataModel(extensions, tables, pages, Fingerprint(extensions), widgets, roleCenters, extensibility, reports);
        model.SetEnums(enums);
        model.UsageCategories = [.. usageCategories.Values];
        model.FileStores = fileStores;
        model.Warnings = warnings;
        return model;
    }

    private static IEnumerable<Type> TableTypes(Assembly assembly) =>
        SafeTypes(assembly).Concat(assembly.IsDefined(typeof(IncludeSdkTablesAttribute), false) ? SafeTypes(typeof(TableEntity).Assembly) : []).Where(t => t is { IsClass: true, IsAbstract: false } && typeof(TableEntity).IsAssignableFrom(t) && !typeof(TableExtension).IsAssignableFrom(t) && !typeof(DotFoundry.Queries.QueryRow).IsAssignableFrom(t));

    private static IEnumerable<Type> TableExtensionTypes(Assembly assembly) =>
        SafeTypes(assembly).Where(t => t is { IsClass: true, IsAbstract: false } && typeof(TableExtension).IsAssignableFrom(t));

    private static IEnumerable<Type> PageTypes(Assembly assembly) =>
        SafeTypes(assembly).Where(t => t is { IsClass: true, IsAbstract: false } && typeof(PageDefinition).IsAssignableFrom(t));

    private static IEnumerable<Type> WidgetTypes(Assembly assembly) =>
        SafeTypes(assembly).Where(t => t is { IsClass: true, IsAbstract: false } && typeof(Widget).IsAssignableFrom(t));

    private static IEnumerable<Type> RoleCenterTypes(Assembly assembly) =>
        SafeTypes(assembly).Where(t => t is { IsClass: true, IsAbstract: false } && typeof(RoleCenter).IsAssignableFrom(t));

    /// <summary>Physical name of a table: its <c>[Table]</c> name, or the class name in snake_case.</summary>
    internal static string TableName(Type type) => type.GetCustomAttribute<TableAttribute>()?.Name ?? Identifiers.ToSnakeCase(type.Name);

    /// <summary>Physical name of a field: its <c>[Field]</c> name, or the property name in snake_case.</summary>
    internal static string FieldName(PropertyInfo property) => property.GetCustomAttribute<FieldAttribute>()?.Name ?? Identifiers.ToSnakeCase(property.Name);

    /// <summary>Caption key of an object: its <c>[Caption]</c>, or its C# name split into words.</summary>
    internal static string Caption(MemberInfo member) => member.GetCustomAttribute<CaptionAttribute>()?.Key ?? ExtensibleEnums.Words(member.Name);

    private static IEnumerable<Type> SafeTypes(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t is not null)!; }
    }

    /// <summary>
    /// Object names (tables, table extensions, pages, widgets, Role Centers, reports, queries…) are unique in an
    /// environment by their C# class name, whatever the namespace: an extension prefixes its objects instead of relying
    /// on namespaces, so a name always points to one object in pages, filters, the API and the UI.
    /// </summary>
    private static bool RegisterTypeName(Type type, Assembly assembly, Dictionary<string, Type> typeNames, List<MetadataError> errors)
    {
        var name = type.Name;
        if (typeNames.TryGetValue(name, out var other))
        {
            errors.Add(new(MetadataErrorCodes.DuplicateTypeName, other.Assembly == assembly
                ? $"Object name '{name}' is used by both '{other.FullName}' and '{type.FullName}' in '{assembly.GetName().Name}'; object names are unique whatever the namespace, rename one."
                : $"Object name '{name}' is used by '{other.FullName}' ('{other.Assembly.GetName().Name}') and '{type.FullName}' ('{assembly.GetName().Name}'); object names are unique in an environment, prefix them with the extension's name.", type.FullName));
            return false;
        }
        typeNames[name] = type;
        return true;
    }
}
