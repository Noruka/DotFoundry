using System.ComponentModel.DataAnnotations;
using NotMappedAttribute = System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute;
using System.Reflection;
using DotFoundry.Globalization;
using System.Security.Cryptography;
using System.Text;
using DotFoundry.Events;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Pages;
using DotFoundry.Security;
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

    private static readonly (string Property, string Id)[] SystemFields =
    [
        (nameof(TableEntity.SystemId), "system_id"),
        (nameof(TableEntity.SystemCreatedAt), "system_created_at"),
        (nameof(TableEntity.SystemCreatedBy), "system_created_by"),
        (nameof(TableEntity.SystemModifiedAt), "system_modified_at"),
        (nameof(TableEntity.SystemModifiedBy), "system_modified_by"),
    ];

    // NullabilityInfoContext is not thread-safe (tests compile models in parallel): one lock per lookup.
    private static readonly NullabilityInfoContext Nullability = new();
    private static readonly Lock NullabilityLock = new();

    private static readonly HashSet<Type> SupportedTypes =
    [
        typeof(string), typeof(bool), typeof(int), typeof(long), typeof(short), typeof(decimal), typeof(double), typeof(float),
        typeof(Guid), typeof(DateOnly), typeof(TimeOnly), typeof(DateTimeOffset), typeof(DateTime), typeof(byte[]),
        typeof(System.Text.Json.JsonDocument),
    ];

    public static MetadataModel Compile(params IEnumerable<Assembly> assemblies)
    {
        var errors = new List<MetadataError>();
        var extensions = new List<ExtensionMetadata>();
        var tables = new List<TableMetadata>();
        var pages = new List<PageMetadata>();
        var tablesByType = new Dictionary<Type, TableMetadata>();
        var typeNames = new Dictionary<string, Type>(StringComparer.Ordinal);
        var removedTables = new List<(string Schema, string Name)>();

        // Extensions in dependency order (and by name among independent ones), so services are registered,
        // subscribers run and table and page extensions merge in a stable order.
        var ordered = OrderByDependencies(assemblies.Distinct().OrderBy(a => a.GetName().Name, StringComparer.Ordinal).ToList(), errors);

        foreach (var assembly in ordered)
        {
            // Their translations: layout captions are looked up across everything loaded.
            Translations.Load(assembly);
            var extension = ReadExtension(assembly, errors);
            if (extension is null) continue;
            extensions.Add(extension);

            foreach (var type in TableTypes(assembly))
            {
                if (!RegisterTypeName(type, assembly, typeNames, errors)) continue;
                if (type.GetCustomAttribute<ObsoletedAttribute>()?.State == ObsoleteState.Removed)
                {
                    removedTables.Add((extension.Schema, TableName(type)));
                    continue;
                }
                var table = CompileTable(type, extension, errors);
                if (table is null) continue;
                tables.Add(table);
                tablesByType[type] = table;
            }
        }

        ValidateDependencies(extensions, errors);
        var usageCategories = CompileUsageCategories(extensions, typeNames, errors);
        var fileStores = CompileFileStores(extensions, typeNames, errors);

        // Table extensions, once all tables exist: each one is a companion table of the table it extends.
        foreach (var extension in extensions)
        {
            foreach (var type in TableExtensionTypes(extension.Assembly))
            {
                if (!RegisterTypeName(type, extension.Assembly, typeNames, errors)) continue;
                var table = CompileTableExtension(type, extension, tablesByType, errors);
                if (table is null) continue;
                tables.Add(table);
                tablesByType[type] = table;
            }
        }

        // Enums, once all tables and extensions exist: an ExtensibleEnum carries the values the other installed
        // extensions add, and the filters that follow already refer to them.
        var enums = CompileEnums(extensions, tables, errors);

        // Relations and calculated fields are resolved once all tables exist, because they can point to
        // a table of another extension (one this one depends on).
        foreach (var table in tables)
            ResolveRelations(table, tablesByType, errors);
        ResolveConditionalReferences(tables);
        foreach (var table in tables)
            ResolveNumberSeries(table, tablesByType, errors);
        // Computed fields, once the FlowFields a Sql expression can use are known.
        foreach (var table in tables)
            ResolveComputed(table, errors);
        // A FlowField sums or filters in SQL: it cannot rely on a computed field that only exists in memory.
        foreach (var field in tables.SelectMany(t => t.Fields).Where(f => f.Flow is not null))
        {
            var memory = new[] { field.Flow!.SourceField }.Concat(field.Flow.Filters.Select(f => f.SourceField)).FirstOrDefault(f => f is { IsInMemory: true });
            if (memory is not null)
                errors.Add(new(MetadataErrorCodes.MemoryComputedInQuery,
                    $"FlowField '{field.Owner.ClrType.Name}.{field.Property.Name}' uses '{memory.Owner.ClrType.Name}.{memory.Property.Name}', a computed field calculated in memory; a FlowField is calculated in SQL (use .Sql for that field).",
                    $"{field.Owner.ClrType.FullName}.{field.Property.Name}"));
        }

        // Queries, once all tables exist with their relations and calculated fields: each one is the read-only
        // table of its row, and pages and widgets use it like any other.
        CompileQueries(extensions, tables, tablesByType, typeNames, errors);

        // Pages are compiled afterwards so they can reference tables of another extension.
        foreach (var extension in extensions)
        {
            foreach (var type in PageTypes(extension.Assembly))
            {
                if (!RegisterTypeName(type, extension.Assembly, typeNames, errors)) continue;
                var page = CompilePage(type, extension, tablesByType, usageCategories, errors);
                if (page is not null) pages.Add(page);
            }
        }

        // Actions and page extensions come last, because a class with [ExtendsPage] can add them to a
        // page of another extension.
        var actions = pages.ToDictionary(p => p.ClrType, p => new List<PageActionMetadata>());
        var layouts = pages.ToDictionary(p => p.ClrType, p => p.Layout);
        var extenders = pages.ToDictionary(p => p.ClrType, p => new List<Type>());
        foreach (var page in pages)
            actions[page.ClrType].AddRange(CompileActions(page.ClrType, page, tablesByType, errors));
        foreach (var extension in extensions)
        {
            foreach (var type in SafeTypes(extension.Assembly).Where(t => t is { IsClass: true, IsAbstract: false }))
            {
                var extends = type.GetCustomAttribute<ExtendsPageAttribute>();
                if (extends is null) continue;
                var page = pages.FirstOrDefault(p => p.ClrType == extends.PageType);
                if (page is null)
                {
                    errors.Add(new(MetadataErrorCodes.ExtendsUnknownPage, $"'{type.Name}' extends {extends.PageType.FullName}, which is not an installed page.", type.FullName));
                    continue;
                }
                actions[page.ClrType].AddRange(CompileActions(type, page, tablesByType, errors));
                StateOutsidePage(type, errors);
                layouts[page.ClrType] = ExtendLayout(type, page, layouts[page.ClrType], errors);
                extenders[page.ClrType].Add(type);
            }
        }
        pages = pages.Select(p => p with { Actions = actions[p.ClrType], Layout = layouts[p.ClrType], ExtendedBy = extenders[p.ClrType] }).ToList();
        foreach (var page in pages)
        {
            ValidateFields(page, errors);
            ValidateElements(page, errors);
            ValidateTotals(page, errors);
            ValidatePreview(page, errors);
            ValidatePersonalization(page, errors);
            ValidatePublic(page, errors);
            ValidateEmbedded(page, errors);
            ValidateChangeLog(page, errors);
            ValidateTriggers(page, errors);
        }
        // Subpages are validated once all pages exist: a card can place a subpage from another extension.
        var pagesByType = pages.ToDictionary(p => p.ClrType);
        foreach (var page in pages)
        {
            ValidateParts(page, pagesByType, errors);
            ValidateOpensCard(page, pagesByType, errors);
            ValidateSearch(page, errors);
        }
        ValidateTablePages(tables, pagesByType, errors);
        ValidateWizards(pages, extensions, errors);
        ValidateWorksheets(pages, errors);
        ValidateQueryPages(pages, pagesByType, errors);
        // API pages, also at the end: their parts are other API pages and their actions are already compiled.
        pages = CompileApis(pages, errors);

        // Reports, once all tables exist; then the ones each page places with [PageReport].
        var reports = CompileReports(extensions, tablesByType, typeNames, usageCategories, errors);
        pages = CompilePageReports(pages, reports, errors);
        pagesByType = pages.ToDictionary(p => p.ClrType);

        foreach (var group in tables.GroupBy(t => (t.Schema, t.Name)).Where(g => g.Count() > 1))
            errors.Add(new(MetadataErrorCodes.DuplicateTableId, $"Table name '{group.Key.Schema}.{group.Key.Name}' is declared by {string.Join(", ", group.Select(t => t.ClrType.FullName))}."));

        // Widgets and Role Centers go last: a Role Center can place widgets from another extension.
        var widgets = new List<WidgetMetadata>();
        var widgetsByType = new Dictionary<Type, WidgetMetadata>();
        foreach (var extension in extensions)
        {
            foreach (var type in WidgetTypes(extension.Assembly))
            {
                if (!RegisterTypeName(type, extension.Assembly, typeNames, errors)) continue;
                var widget = CompileWidget(type, extension, tablesByType, errors);
                if (widget is null) continue;
                widgets.Add(widget);
                widgetsByType[type] = widget;
            }
        }
        var roleCenters = new List<RoleCenterMetadata>();
        foreach (var extension in extensions)
        {
            foreach (var type in RoleCenterTypes(extension.Assembly))
            {
                if (!RegisterTypeName(type, extension.Assembly, typeNames, errors)) continue;
                var roleCenter = CompileRoleCenter(type, extension, widgetsByType, errors);
                if (roleCenter is not null) roleCenters.Add(roleCenter);
            }
        }

        // Subscribers, install steps, jobs, permission sets and service registration.
        var subscribers = new List<SubscriberMetadata>();
        var lifecycles = new List<LifecycleMetadata>();
        var jobs = new List<JobMetadata>();
        var permissionSets = new List<PermissionSetMetadata>();
        var startups = new List<StartupMetadata>();
        foreach (var extension in extensions)
        {
            var types = SafeTypes(extension.Assembly).Where(t => t is { IsClass: true }).ToList();
            foreach (var type in types)
                subscribers.AddRange(CompileSubscribers(type, extension, tablesByType, pagesByType, errors));
            var lifecycleTypes = types.Where(t => !t.IsAbstract && typeof(ExtensionLifecycle).IsAssignableFrom(t)).ToList();
            if (lifecycleTypes.Count > 1)
                errors.Add(new(MetadataErrorCodes.InvalidLifecycle, $"Extension '{extension.Id}' declares {lifecycleTypes.Count} lifecycle classes ({string.Join(", ", lifecycleTypes.Select(t => t.Name))}); only one is allowed.", extension.Id));
            else if (lifecycleTypes.Count == 1)
                lifecycles.Add(new LifecycleMetadata(lifecycleTypes[0], extension));
            foreach (var type in types.Where(t => !t.IsAbstract && typeof(IJob).IsAssignableFrom(t)))
            {
                var job = CompileJob(type, extension, jobs, errors);
                if (job is not null) jobs.Add(job);
            }
            foreach (var type in types.Where(t => !t.IsAbstract && typeof(PermissionSetDefinition).IsAssignableFrom(t)))
            {
                var set = CompilePermissionSet(type, extension, tablesByType, pagesByType, reports, permissionSets, errors);
                if (set is not null) permissionSets.Add(set);
            }
            foreach (var type in types)
                ValidateIndirectPermissions(type, tablesByType, errors);
            foreach (var type in types.Where(t => !t.IsAbstract && typeof(IExtensionStartup).IsAssignableFrom(t)))
            {
                if (type.GetConstructor(Type.EmptyTypes) is null)
                    errors.Add(new(MetadataErrorCodes.InvalidLifecycle, $"'{type.Name}' implements IExtensionStartup and needs a parameterless constructor.", type.FullName));
                else
                    startups.Add(new StartupMetadata(type, extension));
            }
        }

        ValidateVirtualTables(tables, pages, widgets, errors);
        ValidateIcons(extensions, pages, widgets, errors);
        AssignEnums(pages, enums);

        if (errors.Count > 0)
            throw new MetadataException(errors);

        var model = new MetadataModel(extensions, tables, pages, Fingerprint(extensions), widgets, roleCenters,
            new ExtensibilityMetadata(subscribers, lifecycles, jobs, permissionSets, startups, removedTables), reports);
        model.SetEnums(enums);
        model.UsageCategories = [.. usageCategories.Values];
        model.FileStores = fileStores;
        return model;
    }

    /// <summary>
    /// Topological order by <see cref="ExtensionAttribute.Dependencies"/>; an assembly without the attribute or with an unknown
    /// dependency keeps its position (<see cref="ValidateDependencies"/> reports the missing one). A cycle is <c>DF0292</c>.
    /// </summary>
    private static List<Assembly> OrderByDependencies(List<Assembly> assemblies, List<MetadataError> errors)
    {
        var byId = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in assemblies)
        {
            var id = assembly.GetCustomAttribute<ExtensionAttribute>()?.Id;
            if (id is not null) byId.TryAdd(id, assembly);
        }
        var result = new List<Assembly>();
        var path = new List<Assembly>();
        var cycles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(Assembly assembly)
        {
            if (result.Contains(assembly)) return;
            var at = path.IndexOf(assembly);
            if (at >= 0)
            {
                var ids = path.Skip(at).Append(assembly).Select(a => a.GetCustomAttribute<ExtensionAttribute>()!.Id).ToList();
                // The same cycle is found from each of its members: report it once.
                if (cycles.Add(string.Join("|", ids.Skip(1).Order(StringComparer.OrdinalIgnoreCase))))
                    errors.Add(new(MetadataErrorCodes.DependencyCycle, $"The extensions depend on each other in a cycle: {string.Join(" -> ", ids)}. Move what they share to one of them or to a third extension.", ids[0]));
                return;
            }
            path.Add(assembly);
            foreach (var dependency in DependenciesOf(assembly))
            {
                if (byId.TryGetValue(dependency.Id, out var other)) Visit(other);
            }
            path.RemoveAt(path.Count - 1);
            result.Add(assembly);
        }
        foreach (var assembly in assemblies) Visit(assembly);
        return result;
    }

    /// <summary>The readable dependencies; <see cref="ReadExtension"/> reports malformed ones (<c>DF0290</c>).</summary>
    private static IEnumerable<ExtensionDependency> DependenciesOf(Assembly assembly)
    {
        var attribute = assembly.GetCustomAttribute<ExtensionAttribute>();
        foreach (var text in attribute?.Dependencies ?? [])
        {
            if (ExtensionDependency.TryParse(text, out var dependency, out _) && !string.Equals(dependency.Id, attribute!.Id, StringComparison.OrdinalIgnoreCase))
                yield return dependency;
        }
    }

    /// <summary>Each dependency is in the model with the minimum version it requires (<c>DF0291</c>).</summary>
    private static void ValidateDependencies(List<ExtensionMetadata> extensions, List<MetadataError> errors)
    {
        var byId = extensions.GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var extension in extensions)
        {
            foreach (var dependency in extension.Dependencies)
            {
                if (!byId.TryGetValue(dependency.Id, out var installed))
                    errors.Add(new(MetadataErrorCodes.MissingDependency, $"Extension '{extension.Id}' depends on '{dependency}', which is not installed.", extension.Id));
                else if (!dependency.IsSatisfiedBy(installed.Version))
                    errors.Add(new(MetadataErrorCodes.MissingDependency, $"Extension '{extension.Id}' needs '{dependency.Id}' {ExtensionVersion.Format(dependency.MinVersion!)} or later; {ExtensionVersion.Format(installed.Version)} is installed.", extension.Id));
            }
        }
    }

    private static ExtensionMetadata? ReadExtension(Assembly assembly, List<MetadataError> errors)
    {
        var attribute = assembly.GetCustomAttribute<ExtensionAttribute>();
        if (attribute is null)
        {
            if (TableTypes(assembly).Any() || TableExtensionTypes(assembly).Any() || PageTypes(assembly).Any())
                errors.Add(new(MetadataErrorCodes.AssemblyWithoutExtension, $"Assembly '{assembly.GetName().Name}' declares tables or pages but has no [assembly: Extension(...)].", assembly.GetName().Name));
            return null;
        }

        var schema = attribute.Schema ?? Identifiers.ToSnakeCase(attribute.Id);
        if (!Identifiers.IsValid(schema))
            errors.Add(new(MetadataErrorCodes.InvalidId, $"Schema '{schema}' of extension '{attribute.Id}' must be snake_case (^[a-z][a-z0-9_]*$).", attribute.Id));

        var dependencies = new List<ExtensionDependency>();
        foreach (var text in attribute.Dependencies)
        {
            if (!ExtensionDependency.TryParse(text, out var dependency, out var error))
                errors.Add(new(MetadataErrorCodes.InvalidDependency, error, attribute.Id));
            else if (string.Equals(dependency.Id, attribute.Id, StringComparison.OrdinalIgnoreCase))
                errors.Add(new(MetadataErrorCodes.InvalidDependency, $"Extension '{attribute.Id}' cannot depend on itself.", attribute.Id));
            else if (dependencies.Any(d => string.Equals(d.Id, dependency.Id, StringComparison.OrdinalIgnoreCase)))
                errors.Add(new(MetadataErrorCodes.InvalidDependency, $"Extension '{attribute.Id}' declares the dependency on '{dependency.Id}' twice.", attribute.Id));
            else
                dependencies.Add(dependency);
        }

        return new ExtensionMetadata(attribute.Id, attribute.Name ?? attribute.Id, schema, assembly.GetName().Version ?? new Version(0, 0), assembly, dependencies)
        {
            Icons = ExtensionIconReader.Read(assembly, attribute.Id, errors),
        };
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

    private static TableMetadata? CompileTable(Type type, ExtensionMetadata extension, List<MetadataError> errors)
    {
        var tableAttribute = type.GetCustomAttribute<TableAttribute>() ?? new TableAttribute();
        var tableName = TableName(type);
        if (!Identifiers.IsValid(tableName))
            errors.Add(new(MetadataErrorCodes.InvalidId, $"Table name '{tableName}' must be snake_case (^[a-z][a-z0-9_]*$) and at most {Identifiers.MaxLength} characters.", type.FullName));

        var fields = new List<FieldMetadata>();
        // A virtual table has no columns: a company makes no sense and its rows are the same in all companies.
        var isVirtual = tableAttribute.Type == TableType.Virtual;
        var dataPerCompany = tableAttribute.DataPerCompany && !isVirtual;
        if (dataPerCompany)
        {
            // The company goes first: it leads the primary key (and its index) in tables with their own key.
            var info = typeof(TableEntity).GetProperty(nameof(TableEntity.CompanyName))!;
            fields.Add(new FieldMetadata(info, CompanyFieldName, "Company", typeof(string), IsKey: false, IsRequired: true, MaxLength: CompanyNameMaxLength, IsSystem: true, Obsolete: null));
        }
        foreach (var (property, id) in SystemFields)
        {
            var info = typeof(TableEntity).GetProperty(property)!;
            fields.Add(new FieldMetadata(info, id, property, info.PropertyType, IsKey: false, IsRequired: true, MaxLength: null, IsSystem: true, Obsolete: null));
        }

        var removed = new List<string>();
        CompileFields(type, fields, removed, errors);
        // Change log: [NoChangeLog] on a virtual table does nothing, its rows do not go through EF Core.
        var noChangeLog = type.GetCustomAttribute<NoChangeLogAttribute>() is not null;
        if (noChangeLog && isVirtual)
            errors.Add(new(MetadataErrorCodes.InvalidNoChangeLog, $"Table '{type.Name}' is virtual and has [NoChangeLog]; a virtual table is never in the change log.", type.FullName));

        // Without [Key] the key is SystemId, so every table has one. With its own key in a per-company table, the
        // company is part of the key: the same "No." can exist in two companies (SystemId is already unique on its own).
        if (fields.All(f => !f.IsKey))
        {
            var index = fields.FindIndex(f => f.Name == "system_id");
            fields[index] = fields[index] with { IsKey = true };
        }
        else if (dataPerCompany)
        {
            fields[0] = fields[0] with { IsKey = true };
        }

        foreach (var group in fields.GroupBy(f => f.Name).Where(g => g.Count() > 1))
            errors.Add(new(MetadataErrorCodes.DuplicateFieldId, $"Field name '{group.Key}' is used by {string.Join(", ", group.Select(f => f.Property.Name))} in table '{type.Name}'.", type.FullName));
        // A setup table has a single row: its key is PrimaryKey (from SetupTable) and nothing else.
        if (typeof(SetupTable).IsAssignableFrom(type))
            foreach (var key in fields.Where(f => f.IsKey && !f.IsSystem && f.Property.DeclaringType != typeof(SetupTable)))
                errors.Add(new(MetadataErrorCodes.InvalidSetupTable, $"Field '{type.Name}.{key.Property.Name}' has [Key]; a setup table has one row and its key is always PrimaryKey.", $"{type.FullName}.{key.Property.Name}"));
        var autoIncrements = fields.Where(f => f.AutoIncrement).ToList();
        if (autoIncrements.Count > 1)
            errors.Add(new(MetadataErrorCodes.InvalidAutoIncrement, $"Table '{type.Name}' has {autoIncrements.Count} [AutoIncrement] fields ({string.Join(", ", autoIncrements.Select(f => f.Property.Name))}); only one is allowed.", type.FullName));

        if (!tableAttribute.CopyWithCompany && !dataPerCompany)
            errors.Add(new(MetadataErrorCodes.InvalidCopyWithCompany, $"Table '{type.Name}' has CopyWithCompany = false but is not per company ({(isVirtual ? "virtual" : "DataPerCompany = false")}); Copy company never copies it.", type.FullName));

        // Rename: changing the key of a saved row. A virtual table, a setup table, or one with an
        // autoincrement key or no own key (SystemId) has no key the user can change.
        var renameBlocker = isVirtual ? "is virtual"
            : typeof(SetupTable).IsAssignableFrom(type) ? "is a setup table"
            : autoIncrements.Any(f => f.IsKey) ? "has an [AutoIncrement] key"
            : fields.Any(f => f.IsKey && f.Name == "system_id") ? "has no [Key] (its key is SystemId)"
            : null;
        if (renameBlocker is not null && tableAttribute.AllowRenameDeclared && tableAttribute.AllowRename)
            errors.Add(new(MetadataErrorCodes.InvalidAllowRename, $"Table '{type.Name}' has AllowRename = true but {renameBlocker}; its records cannot be renamed.", type.FullName));

        return new TableMetadata(type, tableName, extension, Caption(type), fields, type.GetCustomAttribute<ObsoletedAttribute>()?.State, dataPerCompany,
            removedFields: removed) { IsVirtual = isVirtual, NoChangeLog = noChangeLog, CopyWithCompany = tableAttribute.CopyWithCompany, AllowRename = renameBlocker is null && tableAttribute.AllowRename, Indexes = CompileIndexes(type, tableName, fields, isVirtual, errors) };
    }

    /// <summary>The fields declared by the class (public properties with [Field]); <c>[Obsoleted(Removed)]</c> ones go to <paramref name="removed"/> instead of the model.</summary>
    private static void CompileFields(Type type, List<FieldMetadata> fields, List<string> removed, List<MetadataError> errors)
    {
        var declared = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.DeclaringType != typeof(TableEntity) && p.DeclaringType != typeof(TableExtension) && p.GetIndexParameters().Length == 0 && p.CanRead && p.CanWrite);

        foreach (var property in declared)
        {
            if (property.GetCustomAttribute<NotMappedAttribute>() is not null) continue;
            var fieldName = FieldName(property);
            var computed = property.GetCustomAttribute<ComputedAttribute>() is not null;
            if (!Identifiers.IsValid(fieldName))
                errors.Add(new(MetadataErrorCodes.InvalidId, $"Field name '{fieldName}' must be snake_case (^[a-z][a-z0-9_]*$) and at most {Identifiers.MaxLength} characters.", $"{type.FullName}.{property.Name}"));

            var obsolete = property.GetCustomAttribute<ObsoletedAttribute>()?.State;
            if (obsolete == ObsoleteState.Removed)
            {
                // The declaration is kept for one version so the synchronizer drops the column; the field no longer exists for anything else.
                removed.Add(fieldName);
                continue;
            }

            var clrType = property.PropertyType;
            var underlying = Nullable.GetUnderlyingType(clrType) ?? clrType;
            if (!SupportedTypes.Contains(underlying) && !EnumMetadata.IsEnum(underlying))
                errors.Add(new(MetadataErrorCodes.UnsupportedFieldType, $"Field '{type.Name}.{property.Name}' has type {clrType.Name}, which is not a supported field type.", $"{type.FullName}.{property.Name}"));

            var isKey = property.GetCustomAttribute<KeyAttribute>() is not null;
            // Required if it is a key, has [Required], or is a non-nullable value or reference (string vs string?).
            var isRequired = isKey || property.GetCustomAttribute<RequiredAttribute>() is not null
                || (clrType.IsValueType && Nullable.GetUnderlyingType(clrType) is null)
                || (!clrType.IsValueType && IsNotNullReference(property));
            // Autoincrement only on the key and on int: not int?, not long, not outside the key.
            var autoIncrement = property.GetCustomAttribute<AutoIncrementAttribute>() is not null;
            // A FlowFilter field has no column: it is not required and its nullable type is that of the values it filters.
            var flowFilter = property.GetCustomAttribute<FlowFilterFieldAttribute>() is not null;
            if (flowFilter)
            {
                if (isKey || property.GetCustomAttribute<FlowFieldAttribute>() is not null || property.IsDefined(typeof(TableRelationAttribute)))
                    errors.Add(new(MetadataErrorCodes.InvalidFilter, $"FlowFilter field '{type.Name}.{property.Name}' cannot be a key, a calculated field or a relation.", $"{type.FullName}.{property.Name}"));
                else if (clrType.IsValueType && Nullable.GetUnderlyingType(clrType) is null)
                    errors.Add(new(MetadataErrorCodes.InvalidFilter, $"FlowFilter field '{type.Name}.{property.Name}' must be nullable ({TypeName(clrType)}?): it has no value of its own.", $"{type.FullName}.{property.Name}"));
                isRequired = false;
            }
            if (computed)
            {
                if (isKey || flowFilter || property.GetCustomAttribute<FlowFieldAttribute>() is not null || property.IsDefined(typeof(TableRelationAttribute)))
                    errors.Add(new(MetadataErrorCodes.InvalidComputedField,
                        $"Field '{type.Name}.{property.Name}' has [Computed]; a computed field cannot be a key, a FlowField, a FlowFilter or a relation.",
                        $"{type.FullName}.{property.Name}"));
                isRequired = false;
            }
            var media = property.GetCustomAttribute<MediaAttribute>() is not null;
            if (media && (clrType != typeof(Guid?) || isKey || flowFilter || property.GetCustomAttribute<FlowFieldAttribute>() is not null || property.IsDefined(typeof(TableRelationAttribute))))
                errors.Add(new(MetadataErrorCodes.InvalidMedia,
                    $"Field '{type.Name}.{property.Name}' has [Media], which is only allowed on a Guid? field that is not a key, a calculated field, a FlowFilter or a relation.",
                    $"{type.FullName}.{property.Name}"));
            var userCode = property.GetCustomAttribute<UserCodeAttribute>() is not null;
            if (userCode && (clrType != typeof(string) || property.IsDefined(typeof(TableRelationAttribute)) || flowFilter))
                errors.Add(new(MetadataErrorCodes.InvalidUserCode,
                    $"Field '{type.Name}.{property.Name}' has [UserCode], which is only allowed on a text field without [TableRelation].",
                    $"{type.FullName}.{property.Name}"));
            if (autoIncrement && (!isKey || clrType != typeof(int)))
                errors.Add(new(MetadataErrorCodes.InvalidAutoIncrement,
                    $"Field '{type.Name}.{property.Name}' has [AutoIncrement], which is only allowed on a primary key field ([Key]) of type int{(isKey ? $", not {TypeName(clrType)}" : "")}.",
                    $"{type.FullName}.{property.Name}"));
            // A JSON document is not a value compared as a whole: not a key, relation or calculated field (DF0113).
            if (underlying == typeof(System.Text.Json.JsonDocument)
                && (isKey || flowFilter || property.GetCustomAttribute<FlowFieldAttribute>() is not null || property.IsDefined(typeof(TableRelationAttribute))
                    || property.GetCustomAttribute<UniqueAttribute>() is not null))
                errors.Add(new(MetadataErrorCodes.InvalidJsonField,
                    $"Field '{type.Name}.{property.Name}' is a JSON document (jsonb); it cannot be a key, a relation, a calculated field, a FlowFilter or unique. Filter by its keys instead ({property.Name}/key).",
                    $"{type.FullName}.{property.Name}"));
            var rules = CompileRules(type, property, underlying, flowFilter || computed || property.GetCustomAttribute<FlowFieldAttribute>() is not null, errors);
            var noChangeLog = property.GetCustomAttribute<NoChangeLogAttribute>() is not null;
            if (noChangeLog && (flowFilter || computed || property.GetCustomAttribute<FlowFieldAttribute>() is not null))
                errors.Add(new(MetadataErrorCodes.InvalidNoChangeLog,
                    $"Field '{type.Name}.{property.Name}' has [NoChangeLog] but is not stored (a calculated field or a FlowFilter); only columns are in the change log.",
                    $"{type.FullName}.{property.Name}"));
            fields.Add(new FieldMetadata(
                property,
                fieldName,
                Caption(property),
                clrType,
                isKey,
                isRequired,
                rules.MaxLength,
                IsSystem: false,
                obsolete) { AutoIncrement = autoIncrement && isKey && clrType == typeof(int), IsFlowFilter = flowFilter, IsMedia = media && clrType == typeof(Guid?),
                  IsUserCode = userCode && clrType == typeof(string), NotBlank = rules.NotBlank, MinValue = rules.Min, MaxValue = rules.Max,
                  DecimalPlaces = rules.Decimals, BlankZero = rules.BlankZero, NoChangeLog = noChangeLog, IsSecret = rules.Secret, IsComputed = computed });
        }
    }

    /// <summary>
    /// Field properties: <c>[MaxLength]</c>, <c>[NotBlank]</c>, <c>[MinValue]</c>/<c>[MaxValue]</c>,
    /// <c>[DecimalPlaces]</c> and <c>[BlankZero]</c>, checked against the field type (DF0130–DF0133). What does not fit is
    /// discarded so the rest of the model keeps compiling and all errors are shown.
    /// </summary>
    private static (int? MaxLength, bool NotBlank, IComparable? Min, IComparable? Max, FieldDecimals? Decimals, bool BlankZero, bool Secret) CompileRules(
        Type type, PropertyInfo property, Type underlying, bool calculated, List<MetadataError> errors)
    {
        var where = $"{type.FullName}.{property.Name}";
        var name = $"{type.Name}.{property.Name}";

        var maxLength = property.GetCustomAttribute<MaxLengthAttribute>()?.Length;
        if (maxLength is not null && (underlying != typeof(string) || maxLength <= 0))
        {
            errors.Add(new(MetadataErrorCodes.InvalidMaxLength, underlying != typeof(string)
                ? $"Field '{name}' has [MaxLength] but is a {TypeName(underlying)}; [MaxLength] is only allowed on text fields."
                : $"Field '{name}' has [MaxLength({maxLength})]; the length must be a positive number of characters.", where));
            maxLength = null;
        }

        var notBlank = property.GetCustomAttribute<NotBlankAttribute>() is not null;
        if (notBlank && (underlying != typeof(string) || calculated))
        {
            errors.Add(new(MetadataErrorCodes.InvalidFieldRule, $"Field '{name}' has [NotBlank], which is only allowed on a text field that is stored (not calculated or a FlowFilter).", where));
            notBlank = false;
        }

        var secret = property.GetCustomAttribute<SecretAttribute>() is not null;
        if (secret && (underlying != typeof(string) || calculated))
        {
            errors.Add(new(MetadataErrorCodes.InvalidFieldRule, $"Field '{name}' has [Secret], which is only allowed on a text field that is stored (not calculated or a FlowFilter).", where));
            secret = false;
        }

        var blankZero = property.GetCustomAttribute<BlankZeroAttribute>() is not null;
        if (blankZero && !FieldRules.IsNumeric(underlying))
        {
            errors.Add(new(MetadataErrorCodes.InvalidFieldRule, $"Field '{name}' has [BlankZero], which is only allowed on a numeric field.", where));
            blankZero = false;
        }

        var min = Limit(property.GetCustomAttribute<MinValueAttribute>()?.Value, "MinValue");
        var max = Limit(property.GetCustomAttribute<MaxValueAttribute>()?.Value, "MaxValue");
        if (min is not null && max is not null && min.CompareTo(max) > 0)
        {
            errors.Add(new(MetadataErrorCodes.InvalidValueLimit, $"Field '{name}' has [MinValue({min})] greater than [MaxValue({max})].", where));
            min = max = null;
        }

        FieldDecimals? decimals = null;
        if (property.GetCustomAttribute<DecimalPlacesAttribute>() is { } places)
        {
            if (underlying != typeof(decimal) && underlying != typeof(double) && underlying != typeof(float))
                errors.Add(new(MetadataErrorCodes.InvalidDecimalPlaces, $"Field '{name}' has [DecimalPlaces] but is a {TypeName(underlying)}; it is only allowed on decimal and double fields.", where));
            else if (places.Min < 0 || places.Max > 18 || places.Min > places.Max)
                errors.Add(new(MetadataErrorCodes.InvalidDecimalPlaces, $"Field '{name}' has [DecimalPlaces({places.Min}, {places.Max})]; use 0 to 18 decimals with min not greater than max.", where));
            else
                decimals = new FieldDecimals(places.Min, places.Max);
        }
        return (maxLength, notBlank, min, max, decimals, blankZero, secret);

        IComparable? Limit(object? declared, string attribute)
        {
            if (declared is null) return null;
            if (!FieldRules.IsNumeric(underlying) && !FieldRules.IsDate(underlying))
            {
                errors.Add(new(MetadataErrorCodes.InvalidValueLimit, $"Field '{name}' has [{attribute}] but is a {TypeName(underlying)}; it is only allowed on numeric and date fields.", where));
                return null;
            }
            if (FieldRules.ConvertLimit(declared, underlying) is { } value) return value;
            errors.Add(new(MetadataErrorCodes.InvalidValueLimit, $"Field '{name}' has [{attribute}({declared})], which is not a valid {TypeName(underlying)} (write decimals and dates as invariant text: \"0.01\", \"2020-01-01\").", where));
            return null;
        }
    }

    /// <summary>
    /// A table extension: companion table in its extension's schema, with the extended table's name, key
    /// <c>system_id</c> (the extended row's), the company if the extended table is per-company, and the declared fields.
    /// </summary>
    private static TableMetadata? CompileTableExtension(Type type, ExtensionMetadata extension, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors)
    {
        var attribute = type.GetCustomAttribute<ExtendsTableAttribute>();
        if (attribute is null)
        {
            errors.Add(new(MetadataErrorCodes.InvalidTableExtension, $"'{type.Name}' derives from TableExtension and needs [ExtendsTable(typeof(...))].", type.FullName));
            return null;
        }
        if (!tables.TryGetValue(attribute.TableType, out var extended))
        {
            errors.Add(new(MetadataErrorCodes.InvalidTableExtension, $"'{type.Name}' extends {attribute.TableType.Name}, which is not an installed table.", type.FullName));
            return null;
        }
        if (extended.IsExtension)
        {
            errors.Add(new(MetadataErrorCodes.InvalidTableExtension, $"'{type.Name}' extends {attribute.TableType.Name}, which is itself a table extension; extend {extended.Extends!.ClrType.Name} instead.", type.FullName));
            return null;
        }
        var baseType = type.BaseType;
        while (baseType is not null && !(baseType.IsGenericType && baseType.GetGenericTypeDefinition() == typeof(TableExtension<>))) baseType = baseType.BaseType;
        if (baseType is not null && baseType.GetGenericArguments()[0] != attribute.TableType)
        {
            errors.Add(new(MetadataErrorCodes.InvalidTableExtension, $"'{type.Name}' extends {attribute.TableType.Name} but derives from TableExtension<{baseType.GetGenericArguments()[0].Name}>.", type.FullName));
            return null;
        }
        var name = attribute.Name ?? extended.Name;
        if (!Identifiers.IsValid(name))
            errors.Add(new(MetadataErrorCodes.InvalidId, $"Table name '{name}' must be snake_case (^[a-z][a-z0-9_]*$) and at most {Identifiers.MaxLength} characters.", type.FullName));

        var fields = new List<FieldMetadata>();
        if (extended.DataPerCompany)
        {
            var info = typeof(TableEntity).GetProperty(nameof(TableEntity.CompanyName))!;
            fields.Add(new FieldMetadata(info, CompanyFieldName, "Company", typeof(string), IsKey: false, IsRequired: true, MaxLength: CompanyNameMaxLength, IsSystem: true, Obsolete: null));
        }
        foreach (var (property, id) in SystemFields)
        {
            var info = typeof(TableEntity).GetProperty(property)!;
            fields.Add(new FieldMetadata(info, id, property, info.PropertyType, IsKey: property == nameof(TableEntity.SystemId), IsRequired: true, MaxLength: null, IsSystem: true, Obsolete: null));
        }
        var removed = new List<string>();
        CompileFields(type, fields, removed, errors);

        foreach (var key in fields.Where(f => f.IsKey && !f.IsSystem))
            errors.Add(new(MetadataErrorCodes.InvalidTableExtension, $"Field '{type.Name}.{key.Property.Name}' has [Key]; a table extension shares the key of the table it extends.", $"{type.FullName}.{key.Property.Name}"));
        foreach (var group in fields.GroupBy(f => f.Name).Where(g => g.Count() > 1))
            errors.Add(new(MetadataErrorCodes.DuplicateFieldId, $"Field name '{group.Key}' is used by {string.Join(", ", group.Select(f => f.Property.Name))} in table extension '{type.Name}'.", type.FullName));
        // A field's UI key is "Extension.Property": two extensions with the same class name would be confused otherwise.
        foreach (var other in extended.Extensions.Where(e => e.ClrType.Name == type.Name))
            errors.Add(new(MetadataErrorCodes.InvalidTableExtension, $"'{type.FullName}' and '{other.ClrType.FullName}' extend {extended.ClrType.Name} with the same class name; rename one.", type.FullName));
        // Field names are unique in a table and all its extensions, so that a field added later by the table's own
        // extension does not collide with an extension's: extensions prefix their fields.
        var taken = extended.Fields.Select(f => (f.Property.Name, Owner: extended.ClrType.Name))
            .Concat(extended.Extensions.SelectMany(e => e.Fields.Where(f => !f.IsSystem).Select(f => (f.Property.Name, Owner: e.ClrType.Name))))
            .GroupBy(f => f.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Owner, StringComparer.Ordinal);
        foreach (var field in fields.Where(f => !f.IsSystem))
            if (taken.TryGetValue(field.Property.Name, out var owner))
                errors.Add(new(MetadataErrorCodes.InvalidTableExtension,
                    $"Field '{type.Name}.{field.Property.Name}' has the same name as a field of '{owner}' on table {extended.ClrType.Name}; field names are unique in a table and its extensions, prefix it with the extension's name.",
                    $"{type.FullName}.{field.Property.Name}"));

        return new TableMetadata(type, name, extension, Caption(type), fields, type.GetCustomAttribute<ObsoletedAttribute>()?.State, extended.DataPerCompany,
            extends: extended, removedFields: removed) { Indexes = CompileIndexes(type, name, fields, isVirtual: false, errors) };
    }

    /// <summary>
    /// The table's secondary keys (<see cref="IndexAttribute"/> and <see cref="UniqueAttribute"/>): their fields are columns
    /// of the table itself, without repeats, and no two indexes are identical; a virtual table has no indexes (<c>DF0110</c>).
    /// </summary>
    private static IReadOnlyList<IndexMetadata> CompileIndexes(Type type, string tableName, List<FieldMetadata> fields, bool isVirtual, List<MetadataError> errors)
    {
        var declared = type.GetCustomAttributes<IndexAttribute>().Select(a => (Fields: a.Fields, a.Unique))
            .Concat(fields.Where(f => f.Property.GetCustomAttribute<UniqueAttribute>() is not null).Select(f => (Fields: (IReadOnlyList<string>)[f.Property.Name], Unique: true)))
            .ToList();
        var indexes = new List<IndexMetadata>();
        foreach (var (names, unique) in declared)
        {
            var where = $"{type.FullName}";
            if (isVirtual)
            {
                errors.Add(new(MetadataErrorCodes.InvalidIndex, $"Table '{type.Name}' is virtual and declares an index; a virtual table has no columns to index.", where));
                continue;
            }
            if (names.Count == 0)
            {
                errors.Add(new(MetadataErrorCodes.InvalidIndex, $"Table '{type.Name}' declares an [Index] without fields.", where));
                continue;
            }
            var resolved = new List<FieldMetadata>();
            foreach (var name in names)
            {
                var field = fields.FirstOrDefault(f => f.Property.Name == name);
                // FlowFields are compiled after the indexes, so they are recognised by their attribute here.
                if (field is null || !field.IsStored || field.Property.IsDefined(typeof(FlowFieldAttribute)) || field.IsSystem && name != nameof(TableEntity.SystemId))
                    errors.Add(new(MetadataErrorCodes.InvalidIndex, $"Index on '{type.Name}' names '{name}', which is not a stored field of the table.", where));
                else if (field.IsJson)
                    errors.Add(new(MetadataErrorCodes.InvalidJsonField, $"Index on '{type.Name}' names the JSON field '{name}'; a secondary key cannot include a JSON document.", where));
                else if (resolved.Contains(field))
                    errors.Add(new(MetadataErrorCodes.InvalidIndex, $"Index on '{type.Name}' names '{name}' twice.", where));
                else
                    resolved.Add(field);
            }
            if (resolved.Count != names.Count) continue;
            var columns = string.Join("_", resolved.Select(f => f.Name));
            if (indexes.Any(i => i.Fields.SequenceEqual(resolved)))
            {
                errors.Add(new(MetadataErrorCodes.InvalidIndex, $"Table '{type.Name}' declares the index ({string.Join(", ", names)}) twice.", where));
                continue;
            }
            indexes.Add(new IndexMetadata(IndexName(unique ? "ux" : "ix", tableName, columns), resolved, unique));
        }
        return indexes;
    }

    /// <summary>
    /// <c>ux_table_fields</c> (unique) or <c>ix_table_fields</c>: the PostgreSQL index name, limited to 63 bytes; if
    /// it does not fit, it is truncated and carries a hash of the full name so it does not collide with another.
    /// </summary>
    public static string IndexName(string prefix, string table, string columns)
    {
        var name = $"{prefix}_{table}_{columns}";
        if (name.Length <= 63) return name;
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name)))[..8].ToLowerInvariant();
        return $"{name[..54]}_{hash}";
    }

    /// <summary>
    /// Fills <see cref="FieldMetadata.NumberSeries"/>: the field is a text key field and points to a text field of an
    /// installed setup table (<c>DF0081</c>).
    /// </summary>
    private static void ResolveNumberSeries(TableMetadata table, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors)
    {
        foreach (var field in table.Fields.Where(f => !f.IsSystem))
        {
            var attribute = field.Property.GetCustomAttribute<NumberSeriesAttribute>();
            if (attribute is null) continue;
            var name = $"{table.ClrType.FullName}.{field.Property.Name}";
            if (!field.IsKey || field.ClrType != typeof(string) || table.IsExtension)
            {
                errors.Add(new(MetadataErrorCodes.InvalidNumberSeries, $"Field '{table.ClrType.Name}.{field.Property.Name}' has [NumberSeries], which is only allowed on a primary key field ([Key]) of type string.", name));
                continue;
            }
            if (!tables.TryGetValue(attribute.SetupType, out var setup) || !setup.IsSetup)
            {
                errors.Add(new(MetadataErrorCodes.InvalidNumberSeries, $"Field '{table.ClrType.Name}.{field.Property.Name}' takes its number series from {attribute.SetupType.Name}, which is not an installed setup table (SetupTable).", name));
                continue;
            }
            if (setup.FindField(attribute.SetupField) is not { IsExtensionField: false } setupField || setupField.ClrType != typeof(string))
            {
                errors.Add(new(MetadataErrorCodes.InvalidNumberSeries, $"Field '{table.ClrType.Name}.{field.Property.Name}' takes its number series from {setup.ClrType.Name}.{attribute.SetupField}, which is not a text field of that table.", name));
                continue;
            }
            field.NumberSeries = new NumberSeriesMetadata(setup, setupField);
        }
    }

    /// <summary>Fills <see cref="FieldMetadata.Relation"/> and <see cref="FieldMetadata.Flow"/> for fields with those attributes.</summary>
    private const string NoSeriesSchema = "dotfoundry";
    private const string NoSeriesTable = "no_series";
    private const string EmailAccountTable = "email_account";

    private static void ResolveRelations(TableMetadata table, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors)
    {
        foreach (var field in table.Fields.Where(f => !f.IsSystem))
        {
            var name = $"{table.ClrType.FullName}.{field.Property.Name}";
            var attributes = field.Property.GetCustomAttributes<TableRelationAttribute>().ToList();
            // [NoSeriesCode]: relation to the platform's number series table (dotfoundry.no_series), if it is in the model.
            if (attributes.Count == 0 && field.Property.GetCustomAttribute<NoSeriesCodeAttribute>() is not null
                && tables.Values.FirstOrDefault(t => t.Schema == NoSeriesSchema && t.Name == NoSeriesTable) is { } series)
                attributes.Add(new TableRelationAttribute(series.ClrType) { DisplayField = "Description" });
            // [EmailAccountCode]: relation to the environment's email accounts (dotfoundry.email_account).
            if (field.Property.GetCustomAttribute<Email.EmailAccountCodeAttribute>() is not null)
            {
                if (field.ClrType != typeof(string))
                {
                    errors.Add(new(MetadataErrorCodes.InvalidEmailAccountField, $"Field '{table.ClrType.Name}.{field.Property.Name}' has [EmailAccountCode] but is not text.", name));
                    continue;
                }
                if (attributes.Count == 0 && tables.Values.FirstOrDefault(t => t.Schema == NoSeriesSchema && t.Name == EmailAccountTable) is { } accounts)
                    attributes.Add(new TableRelationAttribute(accounts.ClrType) { DisplayField = "Name" });
            }
            var flow = field.Property.GetCustomAttribute<FlowFieldAttribute>();
            if (attributes.Count > 0 && flow is not null)
            {
                errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"Field '{table.ClrType.Name}.{field.Property.Name}' cannot be both a relation and a calculated field.", name));
                continue;
            }
            if (attributes.Count > 0)
                ResolveFieldRelations(table, field, attributes, tables, errors, name);
            if (flow is not null)
                field.Flow = CompileFlow(table, field, flow, tables, errors, name);
        }
        table.CheckedRelations = [.. table.Fields.Where(f => f.Relations.Any(r => r.IsConditional || r.Filters.Count > 0))];
    }

    /// <summary>
    /// A field's relations: a single one without <c>When</c> is simple (foreign key); several, or with <c>When</c>,
    /// are conditional: they are evaluated in order and the "otherwise" one (without <c>When</c>, at most one) goes last.
    /// </summary>
    private static void ResolveFieldRelations(TableMetadata table, FieldMetadata field, List<TableRelationAttribute> attributes, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors, string name)
    {
        var conditional = attributes.Count > 1 || attributes[0].When is not null;
        var fallbacks = attributes.Count(a => a.When is null);
        if (conditional && fallbacks > 1)
        {
            errors.Add(new(MetadataErrorCodes.AmbiguousRelations, $"Field '{table.ClrType.Name}.{field.Property.Name}' has {fallbacks} [TableRelation] without When; with several relations, each one needs When except, at most, the last one (the \"else\").", name));
            return;
        }
        if (conditional && field.IsKey)
        {
            errors.Add(new(MetadataErrorCodes.InvalidConditionalRelation, $"Field '{table.ClrType.Name}.{field.Property.Name}' is part of the key and has a conditional relation; a key field can only have a simple relation.", name));
            return;
        }
        var relations = new List<TableRelationMetadata>();
        var i = 0;
        foreach (var attribute in attributes.OrderBy(a => a.When is null))
        {
            var constraint = conditional ? $"rel_{table.Name}_{field.Name}_{++i}" : $"fk_{table.Name}_{field.Name}";
            var relation = CompileRelation(table, field, attribute, tables, errors, name, constraint);
            if (relation is null) return;
            if (conditional && attribute.OnDelete != RelationDelete.Restrict)
            {
                errors.Add(new(MetadataErrorCodes.InvalidConditionalRelation, $"Field '{table.ClrType.Name}.{field.Property.Name}' has a conditional relation with OnDelete = {attribute.OnDelete}; a conditional relation has no foreign key and only allows Restrict.", name));
                return;
            }
            var when = Conditions(table, field, attribute.When, table, allowField: false, MetadataErrorCodes.InvalidRelationCondition, "When", errors, name);
            var filters = Conditions(table, field, attribute.Filter, relation.Table, allowField: true, MetadataErrorCodes.InvalidRelationFilter, "Filter", errors, name);
            if (when is null || filters is null) return;
            relations.Add(relation with { When = when, Filters = filters, IsConditional = conditional });
        }
        field.Relations = relations;
        field.Relation = conditional ? null : relations[0];
    }

    /// <summary>
    /// The conditions of a <c>When</c> (on <paramref name="table"/>) or a <c>Filter</c> (on the related table):
    /// comma-separated <c>Field=filter</c>; in a <c>Filter</c>, also <c>Field=FIELD(Property)</c> with the row's value.
    /// Null if any is invalid (the error is already in <paramref name="errors"/>).
    /// </summary>
    private static List<RelationCondition>? Conditions(TableMetadata table, FieldMetadata field, string? text, TableMetadata target, bool allowField, string code, string what, List<MetadataError> errors, string name)
    {
        var conditions = new List<RelationCondition>();
        if (string.IsNullOrWhiteSpace(text)) return conditions;
        string Where() => $"Field '{table.ClrType.Name}.{field.Property.Name}' has a [TableRelation] with {what} = \"{text}\"";
        foreach (var part in SplitConditions(text))
        {
            var equals = part.IndexOf('=');
            if (equals <= 0)
            {
                errors.Add(new(code, $"{Where()}: '{part}' must be Field=filter.", name));
                return null;
            }
            var property = part[..equals].Trim();
            var value = part[(equals + 1)..].Trim();
            var condition = target.Fields.FirstOrDefault(f => f.Property.Name == property && !f.IsSystem);
            if (condition is null || !condition.IsStored)
            {
                errors.Add(new(code, $"{Where()}: '{property}' is not a stored field of {target.ClrType.Name}.", name));
                return null;
            }
            if (!allowField && condition == field)
            {
                errors.Add(new(code, $"{Where()}: a relation cannot depend on its own field.", name));
                return null;
            }
            var fieldReference = System.Text.RegularExpressions.Regex.Match(value, @"^FIELD\(\s*(\w+)\s*\)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (fieldReference.Success)
            {
                var source = table.Fields.FirstOrDefault(f => f.Property.Name == fieldReference.Groups[1].Value && !f.IsSystem);
                if (!allowField || source is null || !source.IsStored || source == field
                    || (Nullable.GetUnderlyingType(source.ClrType) ?? source.ClrType) != (Nullable.GetUnderlyingType(condition.ClrType) ?? condition.ClrType))
                {
                    errors.Add(new(code, allowField
                        ? $"{Where()}: FIELD({fieldReference.Groups[1].Value}) must name another stored field of {table.ClrType.Name} with the type of {target.ClrType.Name}.{condition.Property.Name}."
                        : $"{Where()}: FIELD(...) is only allowed in Filter.", name));
                    return null;
                }
                conditions.Add(new RelationCondition(condition, null, source));
                continue;
            }
            if (FilterExpression.Validate(value, condition.ClrType, condition.Enum) is { } problem)
            {
                errors.Add(new(code, $"{Where()}: '{value}' is not a valid filter for {target.ClrType.Name}.{condition.Property.Name}: {problem}", name));
                return null;
            }
            conditions.Add(new RelationCondition(condition, value, null));
        }
        return conditions;
    }

    /// <summary>Splits a conditions text on commas that are not inside quotes or parentheses.</summary>
    private static IEnumerable<string> SplitConditions(string text)
    {
        var depth = 0;
        var quoted = false;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\'') quoted = !quoted;
            else if (!quoted && c == '(') depth++;
            else if (!quoted && c == ')') depth--;
            else if (!quoted && depth == 0 && c == ',')
            {
                if (text[start..i].Trim() is { Length: > 0 } part) yield return part;
                start = i + 1;
            }
        }
        if (text[start..].Trim() is { Length: > 0 } last) yield return last;
    }

    /// <summary>
    /// The conditional relations pointing to each table, to prevent deleting a referenced row and to carry its key on
    /// rename (with no foreign key, the framework does it).
    /// </summary>
    private static void ResolveConditionalReferences(List<TableMetadata> tables)
    {
        var references = tables.SelectMany(t => t.Fields.SelectMany(f => f.Relations.Where(r => r.IsConditional && !r.Table.IsVirtual).Select(r => new RelationReference(t, f, r))))
            .ToLookup(r => r.Relation.Table);
        foreach (var table in tables)
            table.ConditionalReferences = [.. references[table]];
    }

    /// <summary>
    /// The table's computed fields: runs its <c>IComputedFields&lt;T&gt;.Computed</c>, matches each definition
    /// with its <c>[Computed]</c> field and checks the <c>Sql</c> expressions (which fields they use and that they form no cycle).
    /// </summary>
    private static void ResolveComputed(TableMetadata table, List<MetadataError> errors)
    {
        var type = table.ClrType;
        var computed = table.Fields.Where(f => f.IsComputed).ToList();
        var contract = type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IComputedFields<>));
        if (contract is null)
        {
            foreach (var field in computed)
                errors.Add(new(MetadataErrorCodes.MissingComputedDefinition,
                    $"Field '{type.Name}.{field.Property.Name}' has [Computed] but {type.Name} does not implement IComputedFields<{type.Name}> to define how it is calculated.",
                    $"{type.FullName}.{field.Property.Name}"));
            return;
        }
        if (contract.GetGenericArguments()[0] != type)
        {
            errors.Add(new(MetadataErrorCodes.InvalidComputedFieldsType,
                $"Table '{type.Name}' implements IComputedFields<{contract.GetGenericArguments()[0].Name}>; it must be IComputedFields<{type.Name}>.", type.FullName));
            return;
        }
        if (table.IsExtension)
        {
            errors.Add(new(MetadataErrorCodes.ComputedNotAllowedHere,
                $"Table extension '{type.Name}' has computed fields; computed fields are declared in tables, not in table extensions.", type.FullName));
            return;
        }

        var builder = Activator.CreateInstance(typeof(ComputedBuilder<>).MakeGenericType(type))!;
        try
        {
            type.GetInterfaceMap(contract).TargetMethods.Single().Invoke(null, [builder]);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            errors.Add(new(MetadataErrorCodes.MissingComputedDefinition, $"{type.Name}.Computed failed: {e.InnerException.Message}", type.FullName));
            return;
        }
        var definitions = (List<ComputedDefinition>)builder.GetType().GetProperty("Definitions", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(builder)!;

        for (var i = 0; i < definitions.Count; i++)
        {
            var definition = definitions[i];
            var where = $"{type.FullName}.{definition.Property.Name}";
            var field = computed.FirstOrDefault(f => f.Property.Name == definition.Property.Name);
            if (field is null)
            {
                errors.Add(new(MetadataErrorCodes.MissingComputedDefinition,
                    $"{type.Name}.Computed defines '{definition.Property.Name}', which is not a field with [Computed].", where));
                continue;
            }
            if (definition.Definitions > 1 || field.Computed is not null)
            {
                errors.Add(new(MetadataErrorCodes.InvalidComputedField, $"Computed field '{type.Name}.{field.Property.Name}' is defined more than once.", where));
                continue;
            }
            if (definition.Kind == ComputedKind.None)
            {
                errors.Add(new(MetadataErrorCodes.MissingComputedDefinition,
                    $"Computed field '{type.Name}.{field.Property.Name}' has no definition: add .Sql(…), .Value(…), .ValueAsync(…) or .Batch(…).", where));
                continue;
            }
            if (definition.Kind == ComputedKind.Sql && table.IsVirtual)
            {
                errors.Add(new(MetadataErrorCodes.ComputedNotAllowedHere,
                    $"Computed field '{type.Name}.{field.Property.Name}' uses .Sql in a virtual table, which has no SQL; use .Value, .ValueAsync or .Batch.", where));
                continue;
            }
            field.Computed = new ComputedMetadata
            {
                Kind = definition.Kind, Sql = definition.Sql, Value = definition.Value, ValueAsync = definition.ValueAsync, Batch = definition.Batch, Order = i,
            };
        }
        foreach (var field in computed.Where(f => f.Computed is null && definitions.All(d => d.Property.Name != f.Property.Name)))
            errors.Add(new(MetadataErrorCodes.MissingComputedDefinition,
                $"Field '{type.Name}.{field.Property.Name}' has [Computed] but {type.Name}.Computed does not define it.", $"{type.FullName}.{field.Property.Name}"));

        // What each Sql expression uses: columns, FlowFields and other Sql computed fields, never what only exists in memory.
        foreach (var field in computed.Where(f => f.Computed?.Kind == ComputedKind.Sql))
        {
            var where = $"{type.FullName}.{field.Property.Name}";
            var used = new SqlFieldUses(field.Computed!.Sql!.Parameters[0]);
            used.Visit(field.Computed.Sql.Body);
            var dependencies = new List<FieldMetadata>();
            foreach (var property in used.Properties)
            {
                var dependency = table.Fields.FirstOrDefault(f => f.Property.Name == property.Name);
                if (dependency is null || dependency.IsFlowFilter)
                    errors.Add(new(MetadataErrorCodes.UntranslatableComputed,
                        $"The Sql of computed field '{type.Name}.{field.Property.Name}' uses '{property.Name}', which is not a field of {type.Name}.", where));
                else if (dependency.IsInMemory)
                    errors.Add(new(MetadataErrorCodes.ComputedNotAllowedHere,
                        $"The Sql of computed field '{type.Name}.{field.Property.Name}' uses '{property.Name}', which is calculated in memory; use .Value for this field too.", where));
                else if (!dependencies.Contains(dependency))
                    dependencies.Add(dependency);
            }
            if (used.RowUsedAsValue)
                errors.Add(new(MetadataErrorCodes.UntranslatableComputed,
                    $"The Sql of computed field '{type.Name}.{field.Property.Name}' passes the whole row to a method; it can only use the row's fields.", where));
            field.Computed.Dependencies = dependencies;
        }
        foreach (var field in computed.Where(f => f.Computed?.Kind == ComputedKind.Sql))
        {
            if (InCycle(field, field, []))
                errors.Add(new(MetadataErrorCodes.ComputedCycle,
                    $"Computed field '{type.Name}.{field.Property.Name}' depends on itself through other computed fields.", $"{type.FullName}.{field.Property.Name}"));
        }
        table.MemoryComputedFields = [.. computed.Where(f => f.Computed is { Kind: not ComputedKind.Sql }).OrderBy(f => f.Computed!.Order)];
    }

    private static bool InCycle(FieldMetadata start, FieldMetadata current, HashSet<FieldMetadata> seen)
    {
        foreach (var dependency in current.Computed?.Dependencies ?? [])
        {
            if (dependency == start) return true;
            if (dependency.Computed?.Kind == ComputedKind.Sql && seen.Add(dependency) && InCycle(start, dependency, seen)) return true;
        }
        return false;
    }

    /// <summary>The row properties a Sql expression uses, and whether the whole row is used (passed to a method).</summary>
    private sealed class SqlFieldUses(System.Linq.Expressions.ParameterExpression row) : System.Linq.Expressions.ExpressionVisitor
    {
        public List<PropertyInfo> Properties { get; } = [];
        public bool RowUsedAsValue { get; private set; }

        protected override System.Linq.Expressions.Expression VisitMember(System.Linq.Expressions.MemberExpression node)
        {
            if (node.Expression == row && node.Member is PropertyInfo property)
            {
                Properties.Add(property);
                return node;
            }
            return base.VisitMember(node);
        }

        protected override System.Linq.Expressions.Expression VisitParameter(System.Linq.Expressions.ParameterExpression node)
        {
            if (node == row) RowUsedAsValue = true;
            return node;
        }
    }

    private static TableRelationMetadata? CompileRelation(TableMetadata table, FieldMetadata field, TableRelationAttribute attribute, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors, string name, string constraint)
    {
        if (!tables.TryGetValue(attribute.Table, out var related))
        {
            errors.Add(new(MetadataErrorCodes.InvalidRelation, $"Field '{table.ClrType.Name}.{field.Property.Name}' relates to {attribute.Table.Name}, which is not an installed table.", name));
            return null;
        }

        // The business key: the primary key without the company, which leads it in per-company tables and is set by the platform.
        var relatedKey = related.BusinessKey.ToList();
        FieldMetadata target;
        if (attribute.Field is null)
        {
            if (relatedKey.Count != 1)
            {
                errors.Add(new(MetadataErrorCodes.InvalidRelation, $"Field '{table.ClrType.Name}.{field.Property.Name}' relates to {related.ClrType.Name}, whose primary key has {relatedKey.Count} fields; name the target field.", name));
                return null;
            }
            target = relatedKey[0];
        }
        else
        {
            var found = related.Fields.FirstOrDefault(f => f.Property.Name == attribute.Field);
            if (found is null)
            {
                errors.Add(new(MetadataErrorCodes.InvalidRelation, $"Field '{table.ClrType.Name}.{field.Property.Name}' relates to {related.ClrType.Name}.{attribute.Field}, which does not exist.", name));
                return null;
            }
            var unique = (found.IsKey && relatedKey.Count == 1) || found.Property.Name == nameof(TableEntity.SystemId);
            if (!unique)
            {
                errors.Add(new(MetadataErrorCodes.InvalidRelation, $"Field '{table.ClrType.Name}.{field.Property.Name}' relates to {related.ClrType.Name}.{attribute.Field}, which is neither its primary key nor SystemId.", name));
                return null;
            }
            target = found;
        }

        if (target.IsCalculated || (Nullable.GetUnderlyingType(field.ClrType) ?? field.ClrType) != (Nullable.GetUnderlyingType(target.ClrType) ?? target.ClrType))
        {
            errors.Add(new(MetadataErrorCodes.InvalidRelation, $"Field '{table.ClrType.Name}.{field.Property.Name}' ({field.ClrType.Name}) must have the type of {related.ClrType.Name}.{target.Property.Name} ({target.ClrType.Name}).", name));
            return null;
        }

        FieldMetadata? display = null;
        if (attribute.DisplayField is not null)
        {
            display = related.Fields.FirstOrDefault(f => f.Property.Name == attribute.DisplayField);
            if (display is null)
            {
                errors.Add(new(MetadataErrorCodes.InvalidRelation, $"Field '{table.ClrType.Name}.{field.Property.Name}' shows {related.ClrType.Name}.{attribute.DisplayField}, which does not exist.", name));
                return null;
            }
        }

        // A per-company table's key includes the company: only another per-company table (of the same company) can
        // point to it; a shared table can only relate to it through SystemId. A virtual table has no foreign
        // key: its lookup searches the session's company (an action's options, for example).
        if (related.DataPerCompany && !table.DataPerCompany && !table.IsVirtual && target.Property.Name != nameof(TableEntity.SystemId))
        {
            errors.Add(new(MetadataErrorCodes.RelationAcrossCompanies, $"Field '{table.ClrType.Name}.{field.Property.Name}' relates to {related.ClrType.Name}.{target.Property.Name}, a per-company key, from a table that is not per company; relate to SystemId or make the table DataPerCompany.", name));
            return null;
        }

        // The column is nullable exactly when the field is not required (string? vs string, int? vs int).
        if (attribute.OnDelete == RelationDelete.SetNull && field.IsRequired)
        {
            errors.Add(new(MetadataErrorCodes.InvalidRelation, $"Field '{table.ClrType.Name}.{field.Property.Name}' uses OnDelete = SetNull but does not allow null.", name));
            return null;
        }

        // The constraint name identifies the relation in PostgreSQL errors (a missing key, a blocked delete).
        return new TableRelationMetadata(related, target, display, attribute.OnDelete, constraint) { ShowKey = attribute.ShowKey || display is null };
    }

    private static FlowFieldMetadata? CompileFlow(TableMetadata table, FieldMetadata field, FlowFieldAttribute attribute, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors, string name)
    {
        var prefix = $"Calculated field '{table.ClrType.Name}.{field.Property.Name}'";
        if (field.IsKey)
        {
            errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"{prefix} cannot be part of the primary key.", name));
            return null;
        }
        if (!tables.TryGetValue(attribute.Table, out var source))
        {
            errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"{prefix} reads {attribute.Table.Name}, which is not an installed table.", name));
            return null;
        }

        var needsField = attribute.Method is not (FlowMethod.Count or FlowMethod.Exist);
        FieldMetadata? sourceField = null;
        if (needsField)
        {
            if (attribute.Field is null)
            {
                errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"{prefix} needs the field of {source.ClrType.Name} to {attribute.Method.ToString().ToLowerInvariant()}.", name));
                return null;
            }
            sourceField = source.Fields.FirstOrDefault(f => f.Property.Name == attribute.Field);
            if (sourceField is null || !sourceField.IsStored)
            {
                errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"{prefix} reads {source.ClrType.Name}.{attribute.Field}, which is not a stored field.", name));
                return null;
            }
        }

        var expected = ExpectedFlowType(attribute.Method, sourceField?.ClrType);
        if (expected is null)
        {
            errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"{prefix} cannot {attribute.Method.ToString().ToLowerInvariant()} a {sourceField!.ClrType.Name}.", name));
            return null;
        }
        if (field.ClrType != expected)
        {
            errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"{prefix} must be of type {TypeName(expected)} for {attribute.Method}, not {TypeName(field.ClrType)}.", name));
            return null;
        }

        var filters = new List<FlowFilterMetadata>();
        foreach (var filter in field.Property.GetCustomAttributes<FlowFilterAttribute>())
        {
            var on = source.Fields.FirstOrDefault(f => f.Property.Name == filter.SourceField);
            // It can also filter by a calculated field of the source table (the status of the task it depends on), but only
            // one level deep: that calculated field cannot itself filter by another calculated field.
            if (on is null || on.IsFlowFilter || (on.Property.GetCustomAttribute<FlowFieldAttribute>() is { } nested && FiltersByCalculated(on.Property, nested)))
            {
                errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"{prefix} filters {source.ClrType.Name}.{filter.SourceField}, which is not a stored field or a calculated field over stored fields.", name));
                return null;
            }
            if (new[] { filter.Field is not null, filter.Const is not null, filter.Filter is not null }.Count(x => x) != 1)
            {
                errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"{prefix}: the filter on {filter.SourceField} needs one of Field, Const or Filter.", name));
                return null;
            }
            if (filter.Filter is not null)
            {
                if (FilterExpression.Validate(filter.Filter, on.ClrType, on.Enum) is { } problem)
                {
                    errors.Add(new(MetadataErrorCodes.InvalidFilter, $"{prefix}: the filter '{filter.Filter}' on {source.ClrType.Name}.{filter.SourceField} is not valid: {problem}", name));
                    return null;
                }
                filters.Add(new FlowFilterMetadata(on, null, null, filter.Filter));
            }
            else if (filter.Field is not null)
            {
                // In a table extension, the field belongs to the extension itself or to the table it extends.
                var with = table.Fields.FirstOrDefault(f => f.Property.Name == filter.Field && !(table.IsExtension && f.IsSystem))
                    ?? table.Extends?.Fields.FirstOrDefault(f => f.Property.Name == filter.Field);
                if (with is null || with.IsCalculated)
                {
                    var owners = table.IsExtension ? $"{table.ClrType.Name} or {table.Extends!.ClrType.Name}" : table.ClrType.Name;
                    errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"{prefix}: the filter compares {filter.SourceField} with {filter.Field}, which is not a stored field of {owners}.", name));
                    return null;
                }
                if ((Nullable.GetUnderlyingType(on.ClrType) ?? on.ClrType) != (Nullable.GetUnderlyingType(with.ClrType) ?? with.ClrType))
                {
                    errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"{prefix}: {source.ClrType.Name}.{filter.SourceField} ({TypeName(on.ClrType)}) and {table.ClrType.Name}.{filter.Field} ({TypeName(with.ClrType)}) have different types.", name));
                    return null;
                }
                filters.Add(new FlowFilterMetadata(on, with, null));
            }
            else
            {
                object? constant;
                try
                {
                    constant = ConvertConstant(filter.Const, on.ClrType);
                }
                catch (Exception e) when (e is FormatException or InvalidCastException or ArgumentException or OverflowException)
                {
                    errors.Add(new(MetadataErrorCodes.InvalidFlowField, $"{prefix}: '{filter.Const}' is not a valid value for {source.ClrType.Name}.{filter.SourceField}.", name));
                    return null;
                }
                filters.Add(new FlowFilterMetadata(on, null, constant));
            }
        }

        return new FlowFieldMetadata(attribute.Method, source, sourceField, filters);
    }

    /// <summary>Whether the calculated field filters its source table by another calculated field (not allowed at a second level).</summary>
    private static bool FiltersByCalculated(PropertyInfo property, FlowFieldAttribute flow)
        => property.GetCustomAttributes<FlowFilterAttribute>().Any(f => flow.Table.GetProperty(f.SourceField)?.GetCustomAttribute<FlowFieldAttribute>() is not null);

    /// <summary>Type the property of a calculated field must have, based on the method and the source field.</summary>
    internal static Type? ExpectedFlowType(FlowMethod method, Type? sourceType)
    {
        var underlying = sourceType is null ? null : Nullable.GetUnderlyingType(sourceType) ?? sourceType;
        static Type AsNullable(Type type) => type.IsValueType ? typeof(Nullable<>).MakeGenericType(type) : type;
        switch (method)
        {
            case FlowMethod.Count: return typeof(int);
            case FlowMethod.Exist: return typeof(bool);
            case FlowMethod.Sum:
                return underlying is not null && IsSummable(underlying) ? underlying : null;
            case FlowMethod.Average:
                if (underlying is null || !IsSummable(underlying)) return null;
                return underlying == typeof(int) || underlying == typeof(long) || underlying == typeof(short) ? typeof(double?) : AsNullable(underlying);
            case FlowMethod.Min:
            case FlowMethod.Max:
                return underlying is null || underlying == typeof(bool) || underlying == typeof(byte[]) ? null : AsNullable(underlying);
            case FlowMethod.Lookup:
                return underlying is null ? null : AsNullable(underlying);
            default: return null;
        }
    }

    private static bool IsSummable(Type type) =>
        type == typeof(int) || type == typeof(long) || type == typeof(decimal) || type == typeof(double) || type == typeof(float);

    private static object? ConvertConstant(object? value, Type fieldType)
    {
        var target = Nullable.GetUnderlyingType(fieldType) ?? fieldType;
        if (value is null || target.IsInstanceOfType(value)) return value;
        if (target.IsEnum) return value is string text ? Enum.Parse(target, text, ignoreCase: true) : Enum.ToObject(target, value);
        if (ExtensibleEnums.IsExtensible(target))
            return EnumMetadata.Of(target).Parse(System.Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture))
                ?? throw new ArgumentException($"'{value}' is not a value of {target.Name}.");
        if (target == typeof(Guid)) return Guid.Parse(value.ToString()!);
        if (target == typeof(DateOnly)) return DateOnly.Parse(value.ToString()!, System.Globalization.CultureInfo.InvariantCulture);
        if (target == typeof(DateTimeOffset)) return DateTimeOffset.Parse(value.ToString()!, System.Globalization.CultureInfo.InvariantCulture);
        return System.Convert.ChangeType(value, target, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string TypeName(Type type) => Nullable.GetUnderlyingType(type) is { } inner ? $"{inner.Name}?" : type.Name;

    private static PageMetadata? CompilePage(Type type, ExtensionMetadata extension, Dictionary<Type, TableMetadata> tables, Dictionary<Type, UsageCategoryMetadata> usageCategories, List<MetadataError> errors)
    {
        PageDefinition definition;
        try
        {
            definition = (PageDefinition)Activator.CreateInstance(type)!;
        }
        catch (Exception e)
        {
            errors.Add(new(MetadataErrorCodes.PageWithoutTable, $"Page '{type.Name}' could not be instantiated: {e.GetBaseException().Message}", type.FullName));
            return null;
        }

        if (!tables.TryGetValue(definition.EntityType, out var table))
        {
            errors.Add(new(MetadataErrorCodes.PageWithoutTable, $"Page '{type.Name}' is for {definition.EntityType.Name}, which is not an installed table.", type.FullName));
            return null;
        }

        PageLayout layout;
        try
        {
            // A FactBox, a diagram or a calendar has no tree: it is completed with its groups and subpages.
            using (PageConditions.Enter(type))
                layout = PageLayoutTree.Normalize(definition.BuildLayout());
        }
        catch (Exception e)
        {
            errors.Add(new(MetadataErrorCodes.PageWithoutTable, $"Page '{type.Name}'.Build failed: {e.GetBaseException().Message}", type.FullName));
            return null;
        }

        var variables = CompileVariables(type, definition, table, layout, errors);
        foreach (var field in layout.Columns.Concat(layout.Groups.SelectMany(g => g.Fields)).Concat(layout.FilterFields).Concat(layout.Diagram?.Fields ?? []).Concat(layout.Diagram?.Node.Badges ?? [])
                     .Concat(layout.Planning?.Fields ?? []).Concat(layout.Kanban?.Badges ?? []))
            FieldControls.Validate(table, field, type.Name, errors, variables);
        if (layout.Diagram is { } diagram)
            ValidateDiagram(type, table, diagram, tables, errors);
        ValidatePlanning(type, table, layout, tables, errors);

        var pageAttribute = type.GetCustomAttribute<PageAttribute>();
        var delayedInsert = pageAttribute?.DelayedInsert == true;
        if (delayedInsert && definition.Kind is not (PageKind.List or PageKind.ListPart or PageKind.Card))
            errors.Add(new(MetadataErrorCodes.InvalidDelayedInsert, $"Page '{type.Name}' has DelayedInsert, which is only allowed on a ListPage, ListPartPage or CardPage (it is a {definition.Kind} page).", type.FullName));
        else if (delayedInsert && definition.Kind == PageKind.List)
            ValidateDelayedInsert(type.Name, table, layout, null, type.FullName!, errors);

        // Excel: list actions; on by default in internal lists, and an error on other pages only if explicitly requested.
        var listLike = definition.Kind is PageKind.List or PageKind.ListPart && pageAttribute?.Access is null or PageAccess.Internal;
        foreach (var named in type.GetCustomAttributesData().Where(a => a.AttributeType == typeof(PageAttribute)).SelectMany(a => a.NamedArguments))
            if (named.MemberName is nameof(PageAttribute.ExcelExport) or nameof(PageAttribute.ExcelImport) && named.TypedValue.Value is true && !listLike)
                errors.Add(new(MetadataErrorCodes.InvalidExcelPage, $"Page '{type.Name}' has {named.MemberName} = true, which is only allowed on an internal ListPage or ListPartPage (it is a {definition.Kind} page{(pageAttribute?.Access is PageAccess.Public or PageAccess.Embedded ? $", {pageAttribute.Access}" : "")}).", type.FullName));

        return new PageMetadata(type, type.FullName!, Caption(type), definition.Kind, table, extension, layout,
            pageAttribute?.Category ?? UsageCategory.None) { CustomCategory = ResolveUsageCategory(pageAttribute?.CategoryType, $"Page '{type.Name}'", type.FullName!, usageCategories, errors), DelayedInsert = delayedInsert, Personalizable = definition.Kind != PageKind.Wizard && (pageAttribute?.Personalizable ?? true), ExcelExport = listLike && (pageAttribute?.ExcelExport ?? true), ExcelImport = listLike && (pageAttribute?.ExcelImport ?? true), IsPublic = pageAttribute?.Access == PageAccess.Public, IsEmbeddable = pageAttribute?.Access == PageAccess.Embedded, Variables = variables, HandlesRecords = HandlesRecords(type, table.ClrType), State = CompileState(type, errors),
            OnOpenPage = typeof(IOnOpenPage).IsAssignableFrom(type), OnNewRecord = Implements(type, typeof(IOnNewRecord<>)), OnQueryClosePage = Implements(type, typeof(IOnQueryClosePage<>)),
            Api = definition.Kind == PageKind.Api ? CompileApi(type, table, layout, errors) : null };
    }

    private static bool HandlesRecords(Type page, Type entity)
        => page.IsAssignableTo(typeof(IAfterGetRecord<>).MakeGenericType(entity)) || page.IsAssignableTo(typeof(IAfterGetRecords<>).MakeGenericType(entity));

    /// <summary>
    /// The page variables (<see cref="PageVariableAttribute"/>) as read-only fields, and their rules: supported type,
    /// name different from the table fields, only on this page, outside the filter pane and calculated by the page (DF0084).
    /// </summary>
    private static List<FieldMetadata> CompileVariables(Type type, PageDefinition definition, TableMetadata table, PageLayout layout, List<MetadataError> errors)
    {
        var variables = new List<FieldMetadata>();
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetCustomAttribute<PageVariableAttribute>() is not null))
        {
            var where = $"{type.FullName}.{property.Name}";
            var underlying = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (!property.CanRead || !property.CanWrite || property.GetIndexParameters().Length > 0)
                errors.Add(new(MetadataErrorCodes.InvalidPageVariable, $"Page variable '{type.Name}.{property.Name}' must be a public property with get and set.", where));
            else if (!SupportedTypes.Contains(underlying) && !EnumMetadata.IsEnum(underlying))
                errors.Add(new(MetadataErrorCodes.InvalidPageVariable, $"Page variable '{type.Name}.{property.Name}' has type {property.PropertyType.Name}, which is not a supported field type.", where));
            else if (table.FindField(property.Name) is not null)
                errors.Add(new(MetadataErrorCodes.InvalidPageVariable, $"Page variable '{type.Name}.{property.Name}' has the name of a field of {table.ClrType.Name}; rename it.", where));
            else
                variables.Add(new FieldMetadata(property, Identifiers.ToSnakeCase(property.Name), Caption(property),
                    property.PropertyType, IsKey: false, IsRequired: false, MaxLength: null, IsSystem: false, Obsolete: null) { Owner = table, IsVariable = true });
        }

        var shown = layout.Columns.Concat(layout.Groups.SelectMany(g => g.Fields)).Where(f => f.IsVariable).ToList();
        foreach (var field in shown.Concat(layout.FilterFields.Where(f => f.IsVariable)).DistinctBy(f => f.Property))
        {
            if (field.Property.DeclaringType is not { } owner || !owner.IsAssignableFrom(type) || field.Property.GetCustomAttribute<PageVariableAttribute>() is null)
                errors.Add(new(MetadataErrorCodes.InvalidPageVariable, $"Page '{type.Name}' shows '{field.Property.DeclaringType?.Name}.{field.Property.Name}', which is not a [PageVariable] of the page.", type.FullName));
        }
        foreach (var field in layout.FilterFields.Where(f => f.IsVariable))
            errors.Add(new(MetadataErrorCodes.InvalidPageVariable, $"Page variable '{field.Property.Name}' of page '{type.Name}' cannot be a filter field: it is not in the database.", type.FullName));
        if (shown.Count > 0 && !HandlesRecords(type, table.ClrType))
            errors.Add(new(MetadataErrorCodes.InvalidPageVariable, $"Page '{type.Name}' shows page variables but does not calculate them: implement IAfterGetRecord<{table.ClrType.Name}>.", type.FullName));
        foreach (var handler in type.GetInterfaces().Where(i => i.IsGenericType && (i.GetGenericTypeDefinition() == typeof(IAfterGetRecord<>) || i.GetGenericTypeDefinition() == typeof(IAfterGetRecords<>))))
        {
            if (handler.GetGenericArguments()[0] != table.ClrType)
                errors.Add(new(MetadataErrorCodes.InvalidPageVariable, $"Page '{type.Name}' implements {handler.Name.Split('`')[0]}<{handler.GetGenericArguments()[0].Name}>, but its table is {table.ClrType.Name}.", type.FullName));
        }
        return variables;
    }

    /// <summary>The [PageAction] methods of <paramref name="target"/>, validated against the page's table.</summary>
    private static IEnumerable<PageActionMetadata> CompileActions(Type target, PageMetadata page, Dictionary<Type, TableMetadata> tablesByType, List<MetadataError> errors)
    {
        var entityType = page.Table.ClrType;
        var contextType = typeof(ActionContext<>).MakeGenericType(entityType);
        var selectedType = typeof(IQueryable<>).MakeGenericType(entityType);
        var names = new HashSet<string>(StringComparer.Ordinal);
        // GetMethods does not guarantee declaration order; the metadata token does.
        var methods = target.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<PageActionAttribute>() is not null)
            .OrderBy(m => m.MetadataToken);

        foreach (var method in methods)
        {
            var attribute = method.GetCustomAttribute<PageActionAttribute>()!;
            var name = $"{method.Name}";
            var where = $"{target.FullName}.{method.Name}";
            if (!method.IsPublic || method.IsStatic || method.IsGenericMethodDefinition)
            {
                errors.Add(new(MetadataErrorCodes.InvalidAction, $"Action '{method.Name}' must be a public, non-static, non-generic method.", where));
                continue;
            }
            if (method.ReturnType != typeof(void) && method.ReturnType != typeof(Task) && method.ReturnType != typeof(ValueTask))
            {
                errors.Add(new(MetadataErrorCodes.InvalidAction, $"Action '{method.Name}' must return void, Task or ValueTask.", where));
                continue;
            }
            var parameters = new List<ActionParameter>();
            var parameterTypes = new List<Type>();
            var valid = true;
            TableMetadata? options = null;
            foreach (var parameter in method.GetParameters())
            {
                var type = parameter.ParameterType;
                parameterTypes.Add(type);
                if (type == contextType || type == typeof(ActionContext)) parameters.Add(ActionParameter.Context);
                else if (type == entityType) parameters.Add(ActionParameter.Record);
                else if (type == selectedType) parameters.Add(ActionParameter.Selected);
                else if (type == typeof(IDataContext)) parameters.Add(ActionParameter.Data);
                else if (type == typeof(ICurrentUser)) parameters.Add(ActionParameter.User);
                else if (type == typeof(CancellationToken)) parameters.Add(ActionParameter.CancellationToken);
                else if (type == typeof(ActionFile)) parameters.Add(ActionParameter.File);
                else if (type != entityType && typeof(TableEntity).IsAssignableFrom(type))
                {
                    // The options the user fills in before running: a virtual table without a source.
                    if (tablesByType.GetValueOrDefault(type) is not { IsVirtual: true, IsExtension: false } table)
                        errors.Add(new(MetadataErrorCodes.InvalidActionOptions, $"Action '{method.Name}' receives a {type.Name}; the options of an action are a row of a virtual table ([Table(..., Type = TableType.Virtual)]).", where));
                    else if (options is not null)
                        errors.Add(new(MetadataErrorCodes.InvalidActionOptions, $"Action '{method.Name}' receives {options.ClrType.Name} and {type.Name}; an action has at most one set of options.", where));
                    else
                    {
                        options = table;
                        parameters.Add(ActionParameter.Options);
                        continue;
                    }
                    valid = false;
                }
                else if (type.IsInterface || (type.IsClass && !type.IsValueType && type != typeof(string) && !typeof(TableEntity).IsAssignableFrom(type) && type != typeof(object)))
                    parameters.Add(ActionParameter.Service); // A service: resolved through dependency injection at run time.
                else
                {
                    errors.Add(new(MetadataErrorCodes.InvalidAction, $"Action '{method.Name}' has a parameter of type {type.Name}; allowed: ActionContext<{entityType.Name}>, {entityType.Name}, IQueryable<{entityType.Name}>, IDataContext, ICurrentUser, CancellationToken, ActionFile, a row of a virtual table (the options) or a registered service.", where));
                    valid = false;
                }
            }
            if (!valid) continue;
            if (parameters.Count(p => p == ActionParameter.File) > 1 || (attribute.MaxFileSize <= 0 && parameters.Contains(ActionParameter.File)))
            {
                errors.Add(new(MetadataErrorCodes.InvalidActionFile, $"Action '{method.Name}' receives more than one ActionFile, or its MaxFileSize is not positive.", where));
                continue;
            }
            if (!parameters.Contains(ActionParameter.File) && (attribute.Accept is not null || attribute.MaxFileSize != PageActionAttribute.DefaultMaxFileSize))
            {
                errors.Add(new(MetadataErrorCodes.InvalidActionFile, $"Action '{method.Name}' sets Accept or MaxFileSize but has no ActionFile parameter.", where));
                continue;
            }
            if (!names.Add(name))
            {
                errors.Add(new(MetadataErrorCodes.InvalidAction, $"Action '{method.Name}' is declared twice in '{target.Name}' (overloads are not allowed).", where));
                continue;
            }

            var scope = attribute.Scope != ActionScope.Auto ? attribute.Scope
                : parameters.Contains(ActionParameter.Record) ? ActionScope.Record
                : parameters.Contains(ActionParameter.Selected) ? ActionScope.Selection
                : ActionScope.Page;

            var enabledWhen = Condition(target, method, attribute.Enabled, nameof(PageActionAttribute.Enabled), entityType, scope, where, errors, out var enabledValid);
            var visibleWhen = Condition(target, method, attribute.Visible, nameof(PageActionAttribute.Visible), entityType, scope, where, errors, out var visibleValid);
            if (!enabledValid || !visibleValid) continue;

            yield return new PageActionMetadata(name, attribute.Caption, attribute.Icon, attribute.Area, attribute.Promoted, attribute.Group,
                attribute.Confirm, attribute.Destructive, scope, attribute.Permission, method, target, parameters, attribute.Tooltip)
                { ParameterTypes = parameterTypes, EnabledWhen = enabledWhen, VisibleWhen = visibleWhen, Accept = attribute.Accept, MaxFileSize = attribute.MaxFileSize, Options = options };
        }
    }

    /// <summary>
    /// A virtual table has no PostgreSQL table (<c>DF0100</c>): nothing that needs columns, subqueries or foreign
    /// keys to it, and no pages that read the table without going through the table service (API, diagrams, scheduling, widgets).
    /// </summary>
    private static void ValidateVirtualTables(List<TableMetadata> tables, List<PageMetadata> pages, List<WidgetMetadata> widgets, List<MetadataError> errors)
    {
        foreach (var table in tables.Where(t => t.IsVirtual))
        {
            var where = table.ClrType.FullName;
            foreach (var field in table.Fields.Where(f => f.IsCalculated || f.IsFlowFilter || f.IsMedia || f.AutoIncrement || f.NumberSeries is not null))
                errors.Add(new(MetadataErrorCodes.InvalidVirtualTable, $"Field '{table.ClrType.Name}.{field.Property.Name}' is calculated, a FlowFilter, [Media], [AutoIncrement] or numbered by a series; a virtual table has no columns: its source fills every field.", $"{where}.{field.Property.Name}"));
            foreach (var extension in table.Extensions)
                errors.Add(new(MetadataErrorCodes.InvalidVirtualTable, $"'{extension.ClrType.Name}' extends the virtual table {table.ClrType.Name}; a virtual table cannot be extended.", extension.ClrType.FullName));
            foreach (var page in pages.Where(p => p.Table == table && (p.Kind is PageKind.Api or PageKind.Diagram or PageKind.Calendar or PageKind.Kanban or PageKind.Gantt || p.Layout.Attachments || p.IsPublic)))
                errors.Add(new(MetadataErrorCodes.InvalidVirtualTable, $"Page '{page.ClrType.Name}' is a {page.Kind} page, public or shows attachments over the virtual table {table.ClrType.Name}; only lists, cards and parts can show a virtual table.", page.Name));
            foreach (var widget in widgets.Where(w => w.Table == table))
                errors.Add(new(MetadataErrorCodes.InvalidVirtualTable, $"Widget '{widget.ClrType.Name}' reads the virtual table {table.ClrType.Name}; widgets aggregate in SQL.", widget.Name));
        }
        foreach (var table in tables.Where(t => !t.IsVirtual))
        {
            foreach (var field in table.Fields.Where(f => f.Flow is { } flow && flow.Source.IsVirtual))
                errors.Add(new(MetadataErrorCodes.InvalidVirtualTable, $"Calculated field '{table.ClrType.Name}.{field.Property.Name}' sums the virtual table {field.Flow!.Source.ClrType.Name}; a calculated field is a SQL subquery.", $"{table.ClrType.FullName}.{field.Property.Name}"));
        }
    }

    /// <summary>
    /// The method of an action's <c>Enabled</c>/<c>Visible</c> condition: public, instance, in the same class, without
    /// overloads, returns <c>bool</c> and takes the entity; only on single-row actions (DF0083).
    /// </summary>
    private static MethodInfo? Condition(Type target, MethodInfo action, string? name, string what, Type entityType, ActionScope scope, string where, List<MetadataError> errors, out bool valid)
    {
        valid = true;
        if (name is null) return null;
        var candidates = target.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => m.Name == name).ToList();
        var method = candidates.Count == 1 ? candidates[0] : null;
        // 'bool M()' works for any scope (a page boolean); 'bool M(T)' needs the row.
        var parameters = method?.GetParameters();
        var takesRecord = parameters is [{ } parameter] && parameter.ParameterType == entityType;
        if (method is null || method.ReturnType != typeof(bool) || method.IsGenericMethodDefinition || !(takesRecord || parameters is []))
        {
            errors.Add(new(MetadataErrorCodes.InvalidActionCondition, $"Action '{action.Name}' has {what} = \"{name}\", which must be a public method 'bool {name}()' or 'bool {name}({entityType.Name} record)' of {target.Name}.", where));
            valid = false;
            return null;
        }
        if (takesRecord && scope == ActionScope.Page)
        {
            errors.Add(new(MetadataErrorCodes.InvalidActionCondition, $"Action '{action.Name}' has {what} = \"{name}\" but does not act on a row (scope Page); the condition needs the record.", where));
            valid = false;
            return null;
        }
        return method;
    }

    private static WidgetMetadata? CompileWidget(Type type, ExtensionMetadata extension, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors)
    {
        Widget widget;
        WidgetLayout layout;
        try
        {
            widget = (Widget)Activator.CreateInstance(type)!;
            layout = widget.BuildLayout();
        }
        catch (Exception e)
        {
            errors.Add(new(MetadataErrorCodes.WidgetWithoutTable, $"Widget '{type.Name}' could not be built: {e.GetBaseException().Message}", type.FullName));
            return null;
        }

        TableMetadata? table = null;
        if (widget.EntityType is { } entityType && !tables.TryGetValue(entityType, out table))
        {
            errors.Add(new(MetadataErrorCodes.WidgetWithoutTable, $"Widget '{type.Name}' is for {entityType.Name}, which is not an installed table.", type.FullName));
            return null;
        }

        if (table is not null)
        {
            ValidateFilters($"Widget '{type.Name}'", table, layout.Filters, errors, type.FullName!);
            if (layout.RateFilters is { } rate)
                ValidateFilters($"Widget '{type.Name}'", table, rate, errors, type.FullName!);
        }
        ValidateWidgetPeriods(type, layout, table, errors);
        return new WidgetMetadata(type, type.FullName!, Caption(type), widget.Kind, table, extension, layout);
    }

    /// <summary>Periods, series, comparisons and value widgets (DF0323–DF0325).</summary>
    private static void ValidateWidgetPeriods(Type type, WidgetLayout layout, TableMetadata? table, List<MetadataError> errors)
    {
        var name = type.FullName!;
        void DateField(PropertyInfo? property, string what)
        {
            if (property is null || table is null) return;
            var field = table.FindField(property);
            var underlying = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (field is null)
                errors.Add(new(MetadataErrorCodes.InvalidDatePeriod, $"Widget '{type.Name}' uses {property.Name} for {what}, which is not a field of {table.Name}.", name));
            else if (underlying != typeof(DateOnly) && underlying != typeof(DateTime) && underlying != typeof(DateTimeOffset))
                errors.Add(new(MetadataErrorCodes.InvalidDatePeriod, $"Widget '{type.Name}' uses {field.Key} for {what}, which is not a date ({underlying.Name}).", name));
        }
        if (layout.GroupPeriod is not null)
            DateField(layout.GroupBy, "its date periods");
        if (layout.Kind == WidgetKind.Cue && layout.Period is not null)
            DateField(layout.PeriodProperty, "its period");
        if (layout.Compare is not null && layout.Period is null)
            errors.Add(new(MetadataErrorCodes.InvalidComparison, $"Widget '{type.Name}' compares with another period but declares no Period.", name));
        if (layout.SeriesBy is { } series)
        {
            if (layout.Chart is ChartKind.Pie or ChartKind.Donut)
                errors.Add(new(MetadataErrorCodes.InvalidComparison, $"Widget '{type.Name}' declares Series on a {layout.Chart} chart, which has a single series.", name));
            else if (table is not null && table.FindField(series) is null)
                errors.Add(new(MetadataErrorCodes.InvalidComparison, $"Widget '{type.Name}' uses {series.Name} for its series, which is not a field of {table.Name}.", name));
        }
        if (layout.Kind == WidgetKind.Value && layout.ValueType is { } valueType
            && valueType != typeof(int) && valueType != typeof(long) && valueType != typeof(decimal) && valueType != typeof(double) && valueType != typeof(TimeSpan))
            errors.Add(new(MetadataErrorCodes.InvalidValueWidget, $"Widget '{type.Name}' returns {valueType.Name}; a value widget returns int, long, decimal, double or TimeSpan.", name));
    }

    /// <summary>The fixed filter-syntax filters (<see cref="FilterOperator.Matches"/>) of a widget, a diagram or a view, checked against their field type (DF0082).</summary>
    private static void ValidateFilters(string owner, TableMetadata table, IEnumerable<WidgetFilter> filters, List<MetadataError> errors, string name)
    {
        foreach (var filter in filters.Where(f => f.Operator == FilterOperator.Matches))
        {
            if (table.FindField(filter.Property) is not { } field)
                continue;
            if (FilterExpression.Validate(filter.Value as string, field.ClrType, field.Enum) is { } problem)
                errors.Add(new(MetadataErrorCodes.InvalidFilter, $"{owner} filters {field.Key} with '{filter.Value}', which is not valid: {problem}", name));
            else if (filter.Value is not string { Length: > 0 })
                errors.Add(new(MetadataErrorCodes.InvalidFilter, $"{owner} filters {field.Key} with an empty filter.", name));
        }
    }

    private static RoleCenterMetadata? CompileRoleCenter(Type type, ExtensionMetadata extension, Dictionary<Type, WidgetMetadata> widgets, List<MetadataError> errors)
    {
        RoleCenterLayout layout;
        try
        {
            layout = ((RoleCenter)Activator.CreateInstance(type)!).BuildLayout();
        }
        catch (Exception e)
        {
            errors.Add(new(MetadataErrorCodes.RoleCenterWithoutWidget, $"Role center '{type.Name}' could not be built: {e.GetBaseException().Message}", type.FullName));
            return null;
        }

        var placed = new List<RoleCenterWidget>();
        var seen = new HashSet<Type>();
        // Automatic placement: left to right; what does not fit in the row wraps to the next one.
        var cursorColumn = 1;
        var cursorRow = 1;
        var rowHeight = 0;
        foreach (var placement in layout.Widgets)
        {
            if (!widgets.TryGetValue(placement.WidgetType, out var widget))
            {
                errors.Add(new(MetadataErrorCodes.RoleCenterWithoutWidget, $"Role center '{type.Name}' places {placement.WidgetType.Name}, which is not an installed widget.", type.FullName));
                continue;
            }
            if (!seen.Add(placement.WidgetType))
            {
                errors.Add(new(MetadataErrorCodes.RoleCenterWithoutWidget, $"Role center '{type.Name}' places {placement.WidgetType.Name} twice.", type.FullName));
                continue;
            }
            var columnSpan = Math.Min(placement.ColumnSpan ?? widget.Layout.DefaultColumnSpan, RoleCenterDefaults.Columns);
            var rowSpan = placement.RowSpan ?? widget.Layout.DefaultRowSpan;
            int column, row;
            if (placement.Column is { } fixedColumn && placement.Row is { } fixedRow)
            {
                column = Math.Min(fixedColumn, RoleCenterDefaults.Columns - columnSpan + 1);
                row = fixedRow;
            }
            else
            {
                if (cursorColumn + columnSpan - 1 > RoleCenterDefaults.Columns)
                {
                    cursorColumn = 1;
                    cursorRow += rowHeight;
                    rowHeight = 0;
                }
                column = cursorColumn;
                row = cursorRow;
            }
            // A widget that would cover one placed before it (a pinned widget over an automatic one, or the other way
            // round) moves down until it is clear: overlapping widgets render one behind the other.
            bool Covers(RoleCenterWidget p) =>
                p.Column < column + columnSpan && column < p.Column + p.ColumnSpan && p.Row < row + rowSpan && row < p.Row + p.RowSpan;
            while (placed.Any(Covers))
                row = placed.Where(Covers).Max(p => p.Row + p.RowSpan);
            placed.Add(new RoleCenterWidget(widget, column, row, columnSpan, rowSpan));
            // The cursor continues after the last widget (including a pinned one), like text flow.
            cursorColumn = column + columnSpan;
            cursorRow = row;
            rowHeight = Math.Max(rowHeight, rowSpan);
            if (cursorColumn > RoleCenterDefaults.Columns)
            {
                cursorColumn = 1;
                cursorRow += rowHeight;
                rowHeight = 0;
            }
        }

        return new RoleCenterMetadata(type, type.FullName!, Caption(type), extension, placed, type.GetCustomAttribute<ProfileAttribute>());
    }

    /// <summary>
    /// A diagram needs a title that is a table field, a key field (the declared one, or the primary key if it is a
    /// single field) and, if it reads links from another table or a parent field, that table must be installed and the
    /// source and target fields must have the key field's type.
    /// </summary>
    private static void ValidateDiagram(Type type, TableMetadata table, DiagramLayout diagram, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors)
    {
        if (table.FindField(diagram.Title) is null)
            errors.Add(new(MetadataErrorCodes.InvalidDiagram, $"Diagram '{type.Name}' titles its nodes with '{diagram.Title.Name}', which is not a field of {table.ClrType.Name}.", type.FullName));
        foreach (var field in diagram.Fields)
        {
            if (table.FindField(field.Property) is null)
                errors.Add(new(MetadataErrorCodes.InvalidDiagram, $"Diagram '{type.Name}' shows '{field.Property.Name}', which is not a field of {table.ClrType.Name}.", type.FullName));
        }
        foreach (var filter in diagram.Filters)
        {
            if (table.FindField(filter.Property) is null)
                errors.Add(new(MetadataErrorCodes.InvalidDiagram, $"Diagram '{type.Name}' filters by '{filter.Property.Name}', which is not a field of {table.ClrType.Name}.", type.FullName));
        }
        ValidateFilters($"Diagram '{type.Name}'", table, diagram.Filters, errors, type.FullName!);
        foreach (var badge in diagram.Node.Badges)
        {
            if (table.FindField(badge.Property) is null)
                errors.Add(new(MetadataErrorCodes.InvalidDiagram, $"Diagram '{type.Name}' shows the badge '{badge.Property.Name}', which is not a field of {table.ClrType.Name}.", type.FullName));
        }
        if (diagram.Node.Subtitle is { } subtitle && table.FindField(subtitle) is null)
            errors.Add(new(MetadataErrorCodes.InvalidDiagram, $"Diagram '{type.Name}' subtitles its nodes with '{subtitle.Name}', which is not a field of {table.ClrType.Name}.", type.FullName));
        if (diagram.Node.Accent is { } accent && table.FindField(accent) is null)
            errors.Add(new(MetadataErrorCodes.InvalidDiagram, $"Diagram '{type.Name}' colours its nodes by '{accent.Name}', which is not a field of {table.ClrType.Name}.", type.FullName));

        var key = DiagramKey(table, diagram);
        if (key is null)
        {
            errors.Add(new(MetadataErrorCodes.InvalidDiagram, diagram.Key is null
                ? $"Diagram '{type.Name}' needs Key(...): {table.ClrType.Name} has a primary key of {table.BusinessKey.Count()} fields, and the links need a single one."
                : $"Diagram '{type.Name}' uses '{diagram.Key.Name}' as key, which is not a field of {table.ClrType.Name}.", type.FullName));
            return;
        }
        var keyType = FieldControls.Underlying(key.ClrType);

        if (diagram.Parent is { } parent)
        {
            var parentField = table.FindField(parent);
            if (parentField is null)
                errors.Add(new(MetadataErrorCodes.InvalidDiagramLink, $"Diagram '{type.Name}' links by '{parent.Name}', which is not a field of {table.ClrType.Name}.", type.FullName));
            else if (FieldControls.Underlying(parentField.ClrType) != keyType)
                errors.Add(new(MetadataErrorCodes.InvalidDiagramLink, $"Diagram '{type.Name}' links by '{parent.Name}' ({TypeName(parentField.ClrType)}), which must have the type of the key field '{key.Property.Name}' ({TypeName(key.ClrType)}).", type.FullName));
        }

        if (diagram.Links is { } links)
        {
            if (!tables.TryGetValue(links.LinkTable, out var linkTable))
            {
                errors.Add(new(MetadataErrorCodes.InvalidDiagramLink, $"Diagram '{type.Name}' reads its links from {links.LinkTable.Name}, which is not an installed table.", type.FullName));
                return;
            }
            foreach (var (property, role) in new[] { (links.From, "source"), (links.To, "target") })
            {
                var field = linkTable.FindField(property);
                if (field is null)
                    errors.Add(new(MetadataErrorCodes.InvalidDiagramLink, $"Diagram '{type.Name}' takes the {role} of each link from '{property.Name}', which is not a field of {linkTable.ClrType.Name}.", type.FullName));
                else if (FieldControls.Underlying(field.ClrType) != keyType)
                    errors.Add(new(MetadataErrorCodes.InvalidDiagramLink, $"Diagram '{type.Name}' takes the {role} of each link from '{property.Name}' ({TypeName(field.ClrType)}), which must have the type of the key field '{key.Property.Name}' ({TypeName(key.ClrType)}).", type.FullName));
            }
            if (links.Label is { } label && linkTable.FindField(label) is null)
                errors.Add(new(MetadataErrorCodes.InvalidDiagramLink, $"Diagram '{type.Name}' labels each link with '{label.Name}', which is not a field of {linkTable.ClrType.Name}.", type.FullName));
            if (links.Style is { } style && linkTable.FindField(style) is null)
                errors.Add(new(MetadataErrorCodes.InvalidDiagramLink, $"Diagram '{type.Name}' colours each link by '{style.Name}', which is not a field of {linkTable.ClrType.Name}.", type.FullName));
        }
    }

    /// <summary>
    /// Calendar, kanban and Gantt: each declared field exists in the table and has the type the view can read and
    /// write. The shared parts (title, fields, color, filters) are here, with the code of each page type.
    /// </summary>
    private static void ValidatePlanning(Type type, TableMetadata table, PageLayout layout, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors)
    {
        if (layout.Planning is not { } common) return;
        var code = layout.Calendar is not null ? MetadataErrorCodes.InvalidCalendar : layout.Kanban is not null ? MetadataErrorCodes.InvalidKanban : MetadataErrorCodes.InvalidGantt;
        var kind = layout.Calendar is not null ? "Calendar" : layout.Kanban is not null ? "Kanban" : "Gantt";
        void Error(string message) => errors.Add(new(code, $"{kind} '{type.Name}' {message}.", type.FullName));
        FieldMetadata? Field(PropertyInfo? property, string role)
        {
            if (property is null) return null;
            var field = table.FindField(property);
            if (field is null) Error($"takes the {role} from '{property.Name}', which is not a field of {table.ClrType.Name}");
            return field;
        }
        static Type Bare(Type t) => Nullable.GetUnderlyingType(t) ?? t;
        static bool IsInstant(Type t) => Bare(t) == typeof(DateTime) || Bare(t) == typeof(DateTimeOffset);
        static bool IsDate(Type t) => IsInstant(t) || Bare(t) == typeof(DateOnly);
        static bool IsNumber(Type t) => Bare(t) is var b && (b == typeof(int) || b == typeof(long) || b == typeof(decimal) || b == typeof(double) || b == typeof(float) || b == typeof(short));

        Field(common.Title, "title");
        foreach (var field in common.Fields) Field(field.Property, "field");
        Field(common.Color, "colour");
        foreach (var filter in common.Filters) Field(filter.Property, "filter");
        ValidateFilters($"{kind} '{type.Name}'", table, common.Filters, errors, type.FullName!);

        if (layout.Calendar is { } calendar)
        {
            var start = Field(calendar.Start, "start");
            var startTime = Field(calendar.StartTime, "start time");
            var end = Field(calendar.End, "end");
            var duration = Field(calendar.Duration, "duration");
            Field(calendar.Resource, "resource");
            if (start is not null && startTime is null && !IsDate(start.ClrType))
                Error($"starts at '{start.Name}' ({TypeName(start.ClrType)}), which must be a DateTime, DateTimeOffset or DateOnly");
            if (start is not null && startTime is not null && (Bare(start.ClrType) != typeof(DateOnly) || Bare(startTime.ClrType) != typeof(TimeOnly)))
                Error($"starts at '{start.Name}' and '{startTime.Name}', which must be a DateOnly and a TimeOnly");
            if (start is not null && end is not null && !(startTime is not null ? Bare(end.ClrType) == typeof(TimeOnly) : Bare(end.ClrType) == Bare(start.ClrType)))
                Error($"ends at '{end.Name}' ({TypeName(end.ClrType)}), which must have the type of the start{(startTime is not null ? " time (TimeOnly)" : "")}");
            if (duration is not null && Bare(duration.ClrType) != typeof(int))
                Error($"takes the duration from '{duration.Name}', which must be an int (minutes)");
        }
        else if (layout.Kanban is { } kanban)
        {
            var column = Field(kanban.Column, "column");
            if (column is not null && !EnumMetadata.IsEnum(column.ClrType) && column.Relation is null)
                Error($"makes its columns from '{column.Name}', which must be an enum or a field with a simple [TableRelation] (without When)");
            if (column is not null && column.IsCalculated)
                Error($"makes its columns from '{column.Name}', a calculated field that cannot be changed");
            if (column is not null && EnumMetadata.IsEnum(column.ClrType))
                foreach (var value in kanban.Columns.Concat(kanban.Limits.Keys))
                {
                    if (value.GetType() != Bare(column.ClrType))
                        Error($"names the column '{value}', which is not a value of {Bare(column.ClrType).Name}");
                    else if (column.Enum is { IsExtensible: true } values && values.Find(value) is null)
                        errors.Add(new(MetadataErrorCodes.UnknownEnumValue, $"Kanban page '{type.Name}' names the column '{value}', a value of {Bare(column.ClrType).Name} that no installed extension declares.", type.FullName));
                }
            Field(kanban.Subtitle, "subtitle");
            foreach (var badge in kanban.Badges) Field(badge.Property, "badge");
            if (Field(kanban.Order, "order") is { } order && Bare(order.ClrType) != typeof(int))
                Error($"orders its cards by '{order.Name}', which must be an int");
        }
        else if (layout.Gantt is { } gantt)
        {
            var start = Field(gantt.Start, "start");
            var end = Field(gantt.End, "end");
            if (start is not null && !IsDate(start.ClrType))
                Error($"starts at '{start.Name}' ({TypeName(start.ClrType)}), which must be a DateOnly, DateTime or DateTimeOffset");
            if (start is not null && end is not null && Bare(start.ClrType) != Bare(end.ClrType))
                Error($"ends at '{end.Name}' ({TypeName(end.ClrType)}), which must have the type of the start ({TypeName(start.ClrType)})");
            if (Field(gantt.Progress, "progress") is { } progress && !IsNumber(progress.ClrType))
                Error($"takes the progress from '{progress.Name}', which must be a number (a percentage)");
            var key = gantt.Key is { } keyProperty ? Field(keyProperty, "key") : table.BusinessKey.Count() == 1 ? table.BusinessKey.Single() : null;
            if (key is null && (gantt.Parent is not null || gantt.Links is not null))
                Error($"needs Key(...): {table.ClrType.Name} has a primary key of {table.BusinessKey.Count()} fields, and the parent and the dependencies need a single one");
            if (Field(gantt.Parent, "parent") is { } parent && key is not null && Bare(parent.ClrType) != Bare(key.ClrType))
                Error($"takes the parent from '{parent.Name}' ({TypeName(parent.ClrType)}), which must have the type of the key '{key.Name}' ({TypeName(key.ClrType)})");
            if (gantt.Links is { } links)
            {
                if (!tables.TryGetValue(links.LinkTable, out var linkTable))
                    Error($"reads its dependencies from {links.LinkTable.Name}, which is not an installed table");
                else
                    foreach (var (property, role) in new[] { (links.From, "from"), (links.To, "to") })
                    {
                        var field = linkTable.FindField(property);
                        if (field is null)
                            Error($"takes the {role} of each dependency from '{property.Name}', which is not a field of {linkTable.ClrType.Name}");
                        else if (key is not null && Bare(field.ClrType) != Bare(key.ClrType))
                            Error($"takes the {role} of each dependency from '{property.Name}' ({TypeName(field.ClrType)}), which must have the type of the key '{key.Name}' ({TypeName(key.ClrType)})");
                    }
            }
        }
    }

    /// <summary>The field identifying a Gantt task for parent and dependencies: the declared one, or the business key if it is a single field.</summary>
    public static FieldMetadata? GanttKey(TableMetadata table, GanttLayout gantt)
        => gantt.Key is { } key ? table.FindField(key) : table.BusinessKey.Count() == 1 ? table.BusinessKey.Single() : null;

    /// <summary>The field identifying a node in links: the one declared with <c>Key(...)</c>, or the business key if it is a single field.</summary>
    public static FieldMetadata? DiagramKey(TableMetadata table, DiagramLayout diagram)
        => diagram.Key is { } key ? table.FindField(key) : table.BusinessKey.Count() == 1 ? table.BusinessKey.Single() : null;

    /// <summary>
    /// A subpage must be an installed FactBox or ListPart page (only ListPart in the content area), and each
    /// link must join a field of its table with a field of the same type in the host table.
    /// </summary>
    /// <summary>
    /// An inline-insert list can only insert if the user can fill in the key: each field of
    /// <see cref="TableMetadata.KeyToFill"/> must be an editable column or come through the subpage link.
    /// </summary>
    private static void ValidateDelayedInsert(string pageName, TableMetadata table, PageLayout layout, IReadOnlyCollection<string>? linked, string where, List<MetadataError> errors)
    {
        foreach (var key in table.KeyToFill)
        {
            var editable = layout.Columns.Any(c => c.Property.Name == key.Property.Name && c.Property.DeclaringType!.IsAssignableFrom(table.ClrType) && !c.ReadOnly);
            if (!editable && linked?.Contains(key.Property.Name) != true)
                errors.Add(new(MetadataErrorCodes.InvalidDelayedInsert,
                    $"Page '{pageName}' has DelayedInsert but key field '{table.ClrType.Name}.{key.Property.Name}' is not an editable column{(linked is null ? "" : " nor linked to the host page")}, so a new line could never be inserted. Add the column or make the field [AutoIncrement].",
                    where));
        }
    }

    /// <summary>
    /// <c>OpensCard</c>: the card is an installed <c>CardPage</c> (not a setup page), the key is a field of the list's table
    /// with the type of the card's key (its single-field primary key or <c>SystemId</c>), and the list does not also declare
    /// its own card (<c>DF0111</c>).
    /// </summary>
    private static void ValidateOpensCard(PageMetadata page, Dictionary<Type, PageMetadata> pages, List<MetadataError> errors)
    {
        if (page.Layout.OpensCard is not { } type) return;
        void Error(string message) => errors.Add(new(MetadataErrorCodes.InvalidOpensCard, $"Page '{page.ClrType.Name}' opens '{type.Name}' {message}.", page.Name));
        if (page.Kind is not (PageKind.List or PageKind.ListPart))
        {
            Error($"from a {page.Kind} page; only a list opens a card of another table");
            return;
        }
        if (page.Layout.CardPageType is not null)
        {
            Error("and also declares CardPage; a list opens one card");
            return;
        }
        if (!pages.TryGetValue(type, out var card) || card.Kind != PageKind.Card || card.Table.IsSetup)
        {
            Error("which is not an installed CardPage of a table with a key");
            return;
        }
        var key = page.Layout.OpensCardKey is { } property ? page.Table.FindField(property) : null;
        if (key is null || !key.IsStored && !key.IsCalculated)
        {
            Error($"by '{page.Layout.OpensCardKey?.Name}', which is not a field of {page.Table.ClrType.Name}");
            return;
        }
        var target = card.Table.BusinessKey.ToList();
        var targetType = target.Count == 1 ? target[0].ClrType : typeof(Guid);
        static Type Plain(Type t) => Nullable.GetUnderlyingType(t) ?? t;
        if (target.Count > 1 || Plain(key.ClrType) != Plain(targetType))
            Error($"by '{key.Property.Name}' ({TypeName(key.ClrType)}), but {card.Table.ClrType.Name} is opened by {(target.Count > 1 ? "a key of " + target.Count + " fields" : TypeName(targetType))}");
    }

    private static void ValidateParts(PageMetadata page, Dictionary<Type, PageMetadata> pages, List<MetadataError> errors)
    {
        foreach (var part in page.Layout.Parts)
        {
            if (!pages.TryGetValue(part.PartPageType, out var partPage))
            {
                errors.Add(new(MetadataErrorCodes.InvalidPagePart, $"Page '{page.ClrType.Name}' places '{part.PartPageType.Name}', which is not an installed page.", page.Name));
                continue;
            }
            // A FactBox or a ListPart fits anywhere (a FactBox in the content area too).
            if (partPage.Kind is not (PageKind.FactBox or PageKind.ListPart))
            {
                errors.Add(new(MetadataErrorCodes.InvalidPagePart, $"Page '{page.ClrType.Name}' places '{partPage.ClrType.Name}' as a {(part.Area == PartArea.Content ? "part" : "FactBox")}, but it is a {partPage.Kind} page (only FactBoxPage and ListPartPage go there).", page.Name));
                continue;
            }
            // With FromPart, the host side of the link is the selected row of another subpage of the page.
            var host = page.Table;
            if (part.FromPart is { } fromName)
            {
                var source = page.Layout.Parts.FirstOrDefault(p => p.ElementName == fromName);
                var sourcePage = source is null ? null : pages.GetValueOrDefault(source.PartPageType);
                if (source is null || ReferenceEquals(source, part) || source.ElementName == part.ElementName || sourcePage is null || sourcePage.Kind != PageKind.ListPart)
                {
                    errors.Add(new(MetadataErrorCodes.InvalidFromPart, $"Page '{page.ClrType.Name}' makes '{part.ElementName}' follow '{fromName}', which is not another ListPart of the page.", page.Name));
                    continue;
                }
                host = sourcePage.Table;
            }
            foreach (var link in part.Links)
            {
                var partField = partPage.Table.Fields.FirstOrDefault(f => f.Property.Name == link.PartProperty.Name && f.Property.DeclaringType!.IsAssignableFrom(partPage.Table.ClrType));
                var hostField = host.Fields.FirstOrDefault(f => f.Property.Name == link.HostProperty.Name && f.Property.DeclaringType!.IsAssignableFrom(host.ClrType));
                var code = part.FromPart is null ? MetadataErrorCodes.InvalidPartLink : MetadataErrorCodes.InvalidFromPart;
                if (partField is null || !link.PartProperty.DeclaringType!.IsAssignableFrom(partPage.Table.ClrType))
                    errors.Add(new(MetadataErrorCodes.InvalidPartLink, $"Page '{page.ClrType.Name}' links '{partPage.ClrType.Name}' by '{link.PartProperty.DeclaringType?.Name}.{link.PartProperty.Name}', which is not a field of {partPage.Table.ClrType.Name}.", page.Name));
                else if (hostField is null || !link.HostProperty.DeclaringType!.IsAssignableFrom(host.ClrType))
                    errors.Add(new(code, $"Page '{page.ClrType.Name}' links '{partPage.ClrType.Name}' by '{link.HostProperty.Name}', which is not a field of {host.ClrType.Name}.", page.Name));
                else if ((Nullable.GetUnderlyingType(partField.ClrType) ?? partField.ClrType) != (Nullable.GetUnderlyingType(hostField.ClrType) ?? hostField.ClrType))
                    errors.Add(new(code, $"Page '{page.ClrType.Name}' links '{partPage.Table.ClrType.Name}.{partField.Property.Name}' ({partField.ClrType.Name}) with '{host.ClrType.Name}.{hostField.Property.Name}' ({hostField.ClrType.Name}): the fields must have the same type.", page.Name));
            }
            // An inline-insert subpage receives part of its key through the link (the lines' "Document No.").
            if (partPage.DelayedInsert)
                ValidateDelayedInsert(partPage.ClrType.Name, partPage.Table, partPage.Layout, [.. part.Links.Select(l => l.PartProperty.Name)], page.Name, errors);
        }
    }

    /// <summary>
    /// Merges what a <see cref="PageExtension{TEntity}"/> class with <see cref="ExtendsPageAttribute"/> adds to the page:
    /// columns and fields next to existing ones (<c>After</c>/<c>Before</c>), in a group or at the end; groups after the last
    /// group; new filters and subpages at the end; and elements placed with anchors in the tree (<see cref="ExtendElements"/>). A
    /// class with [ExtendsPage] that only has actions does not change the layout.
    /// </summary>
    private static PageLayout ExtendLayout(Type type, PageMetadata page, PageLayout layout, List<MetadataError> errors)
    {
        var baseType = type.BaseType;
        while (baseType is not null && !(baseType.IsGenericType && baseType.GetGenericTypeDefinition() == typeof(PageExtension<>))) baseType = baseType.BaseType;
        if (baseType is null) return layout;
        if (baseType.GetGenericArguments()[0] != page.Table.ClrType)
        {
            errors.Add(new(MetadataErrorCodes.InvalidPageExtension, $"'{type.Name}' extends {page.ClrType.Name}, whose table is {page.Table.ClrType.Name}, but derives from PageExtension<{baseType.GetGenericArguments()[0].Name}>.", type.FullName));
            return layout;
        }

        PageExtensionLayout added;
        try
        {
            using (PageConditions.Enter(type))
                added = (PageExtensionLayout)type.GetMethod(nameof(PageExtension<TableEntity>.BuildLayout))!.Invoke(Activator.CreateInstance(type), null)!;
        }
        catch (Exception e)
        {
            errors.Add(new(MetadataErrorCodes.InvalidPageExtension, $"'{type.Name}'.Build failed: {e.GetBaseException().Message}", type.FullName));
            return layout;
        }

        bool Known(PropertyInfo property, string what)
        {
            if (page.Table.FindField(property) is not null) return true;
            errors.Add(new(MetadataErrorCodes.InvalidPageExtension, $"'{type.Name}' {what} '{property.DeclaringType?.Name}.{property.Name}', which is not a field of {page.Table.ClrType.Name} or of its table extensions.", type.FullName));
            return false;
        }

        var columns = layout.Columns.ToList();
        foreach (var placed in added.Columns)
        {
            if (!Known(placed.Field.Property, "adds column")) continue;
            if (page.Kind is not (PageKind.List or PageKind.ListPart or PageKind.Worksheet))
            {
                errors.Add(new(MetadataErrorCodes.InvalidPageExtension, $"'{type.Name}' adds a column to {page.ClrType.Name}, which is not a list.", type.FullName));
                continue;
            }
            Place(columns, placed, type, errors);
        }

        var filterFields = layout.FilterFields.ToList();
        foreach (var field in added.FilterFields)
        {
            if (Known(field.Property, "adds filter field")) filterFields.Add(field);
        }

        // Groups, fields, subpages and anchored elements merge into the page tree.
        return ExtendElements(type, page, layout with { Columns = columns, FilterFields = filterFields, Views = [.. layout.Views, .. added.Views] }, added, Known, errors);
    }

    private static void Place(List<PageFieldLayout> fields, PlacedFieldLayout placed, Type type, List<MetadataError> errors)
    {
        if (fields.Any(f => SameProperty(f.Property, placed.Field.Property)))
        {
            errors.Add(new(MetadataErrorCodes.InvalidPageExtension, $"'{type.Name}' adds '{placed.Field.Property.Name}', which the page already shows.", type.FullName));
            return;
        }
        var anchor = placed.After ?? placed.Before;
        if (anchor is null)
        {
            fields.Add(placed.Field);
            return;
        }
        var index = fields.FindIndex(f => SameProperty(f.Property, anchor));
        if (index < 0)
        {
            errors.Add(new(MetadataErrorCodes.InvalidPageExtension, $"'{type.Name}' places '{placed.Field.Property.Name}' next to '{anchor.Name}', which the page does not show.", type.FullName));
            return;
        }
        fields.Insert(placed.After is not null ? index + 1 : index, placed.Field);
    }

    private static bool SameProperty(PropertyInfo a, PropertyInfo b) => a.Name == b.Name && a.DeclaringType == b.DeclaringType;

    /// <summary>Every field the page shows (columns, groups, filters) is a field of its table or of a table extension.</summary>
    private static void ValidateFields(PageMetadata page, List<MetadataError> errors)
    {
        var shown = page.Layout.Columns.Concat(page.Layout.Groups.SelectMany(g => g.Fields)).Concat(page.Layout.FilterFields);
        foreach (var field in shown)
        {
            if (page.FindField(field.Property) is null && !field.IsVariable)
                errors.Add(new(MetadataErrorCodes.PageWithoutTable, $"Page '{page.ClrType.Name}' shows '{field.Property.DeclaringType?.Name}.{field.Property.Name}', which is not a field of {page.Table.ClrType.Name}.", page.Name));
        }
        // A FlowFilter field has no value to render: it only goes in the filter pane.
        foreach (var field in page.Layout.Columns.Concat(page.Layout.Groups.SelectMany(g => g.Fields)))
        {
            if (page.Table.FindField(field.Property) is { IsFlowFilter: true } flowFilter)
                errors.Add(new(MetadataErrorCodes.InvalidFilter, $"Page '{page.ClrType.Name}' shows the FlowFilter field '{flowFilter.Key}' as a column or field; it has no value: users set it in the filter pane (Filter totals by).", page.Name));
        }
        foreach (var view in page.Layout.Views)
        {
            if (string.IsNullOrWhiteSpace(view.Caption) || view.Filters.Count == 0)
                errors.Add(new(MetadataErrorCodes.InvalidFilter, $"Page '{page.ClrType.Name}' has a view without a caption or without filters.", page.Name));
            foreach (var filter in view.Filters.Where(f => page.Table.FindField(f.Property) is null))
                errors.Add(new(MetadataErrorCodes.PageWithoutTable, $"View '{view.Caption}' of page '{page.ClrType.Name}' filters '{filter.Property.Name}', which is not a field of {page.Table.ClrType.Name}.", page.Name));
            ValidateFilters($"View '{view.Caption}' of page '{page.ClrType.Name}'", page.Table, view.Filters, errors, page.Name);
        }
        if (page.Layout.Views.GroupBy(v => v.Caption, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } repeated)
            errors.Add(new(MetadataErrorCodes.InvalidFilter, $"Page '{page.ClrType.Name}' has two views called '{repeated.Key}'.", page.Name));
        foreach (var filter in page.Layout.TableView.Where(f => page.Table.FindField(f.Property) is null))
            errors.Add(new(MetadataErrorCodes.PageWithoutTable, $"The SourceTableView of page '{page.ClrType.Name}' filters '{filter.Property.Name}', which is not a field of {page.Table.ClrType.Name}.", page.Name));
        ValidateFilters($"The SourceTableView of page '{page.ClrType.Name}'", page.Table, page.Layout.TableView, errors, page.Name);
    }

    /// <summary>
    /// A list's totals (<c>Total()</c>, <c>ShowCount()</c>): only numeric columns of a list or list subpage,
    /// that are not page variables (DF0320).
    /// </summary>
    private static void ValidateTotals(PageMetadata page, List<MetadataError> errors)
    {
        void Error(string message) => errors.Add(new(MetadataErrorCodes.InvalidTotal, $"Page '{page.ClrType.Name}' {message}.", page.Name));
        var isList = page.Kind is PageKind.List or PageKind.ListPart or PageKind.Worksheet;
        if (page.Layout.ShowCount && !isList)
            Error($"asks for ShowCount, but it is a {page.Kind} page; the totals bar is only under a list");
        foreach (var field in page.Layout.Groups.SelectMany(g => g.Fields).Concat(page.Layout.FilterFields).Where(f => f.Total is not null))
            Error($"asks for a total on '{field.Property.Name}', which is not a list column");
        foreach (var column in page.Layout.Columns.Where(c => c.Total is not null))
        {
            if (!isList)
                Error($"asks for a total on '{column.Property.Name}', but it is a {page.Kind} page; totals are only under a list");
            else if (column.IsVariable)
                Error($"asks for a total on the page variable '{column.Property.Name}'; totals are calculated in SQL over table fields");
            else if (page.Table.FindField(column.Property) is { IsInMemory: true })
                errors.Add(new(MetadataErrorCodes.MemoryComputedInQuery,
                    $"Page '{page.ClrType.Name}' asks for a total on '{column.Property.Name}', a computed field calculated in memory; totals are calculated in SQL (use .Sql for this field).", page.Name));
            else if (!FieldControls.IsNumeric(FieldControls.Underlying(column.Property.PropertyType)))
                Error($"asks for a total on '{column.Property.Name}', which is not a number ({column.Property.PropertyType.Name})");
        }
    }

    /// <summary><c>Hidden()</c> and <c>Locked()</c> (DF0321): not both, and <c>Hidden()</c> never on the key or a required field.</summary>
    private static void ValidatePersonalization(PageMetadata page, List<MetadataError> errors)
    {
        var items = page.Layout.Columns.Concat(page.Layout.Groups.SelectMany(g => g.Fields));
        foreach (var item in items.Where(f => f.Hidden))
        {
            if (item.Locked)
                errors.Add(new(MetadataErrorCodes.InvalidPersonalization, $"Page '{page.ClrType.Name}' marks '{item.Property.Name}' both Hidden and Locked.", page.Name));
            else if (!item.IsVariable && page.Table.FindField(item.Property) is { } field && (field.IsKey || field.Property.IsDefined(typeof(System.ComponentModel.DataAnnotations.RequiredAttribute), true)))
                errors.Add(new(MetadataErrorCodes.InvalidPersonalization, $"Page '{page.ClrType.Name}' hides '{item.Property.Name}', which is {(field.IsKey ? "part of the key" : "required")} and always shown.", page.Name));
        }
    }

    /// <summary>A list's preview pane (<c>Preview(field)</c>): the field is a <c>[Media]</c> field of the page's table (DF0322).</summary>
    private static void ValidatePreview(PageMetadata page, List<MetadataError> errors)
    {
        if (page.Layout.Preview is not { } preview) return;
        if (page.IsPublic)
            errors.Add(new(MetadataErrorCodes.InvalidPreview, $"Page '{page.ClrType.Name}' is public and shows a file preview; public pages show no files.", page.Name));
        if (preview.Field is { } property && page.Table.FindField(property) is not { IsMedia: true })
            errors.Add(new(MetadataErrorCodes.InvalidPreview, $"Page '{page.ClrType.Name}' previews '{property.Name}', which is not a [Media] field of {page.Table.Name}.", page.Name));
    }

    /// <summary>
    /// A public page (no session) is a sign-up form or a read-only list, nothing else: no actions,
    /// subpages, FactBoxes or attachments, and a list without a card or editing (DF0088).
    /// </summary>
    /// <summary>An embeddable page (<c>PageAccess.Embedded</c>) is a single-record card or a diagram (DF0326).</summary>
    private static void ValidateEmbedded(PageMetadata page, List<MetadataError> errors)
    {
        if (!page.IsEmbeddable) return;
        if (page.Kind is not (PageKind.Card or PageKind.Diagram))
            errors.Add(new(MetadataErrorCodes.InvalidEmbeddedPage, $"Embedded page '{page.ClrType.Name}' is a {page.Kind} page; only a CardPage (one record) or a DiagramPage can be embedded.", page.Name));
        else if (page.Table.IsSetup)
            errors.Add(new(MetadataErrorCodes.InvalidEmbeddedPage, $"Embedded page '{page.ClrType.Name}' shows a setup table.", page.Name));
    }

    /// <summary>
    /// The change log FactBox (<c>ChangeLog()</c>) is only allowed on a list or card of a table that is
    /// logged: not virtual, not a table extension, and without <c>[NoChangeLog]</c> (DF0280).
    /// </summary>
    private static void ValidateChangeLog(PageMetadata page, List<MetadataError> errors)
    {
        if (!page.Layout.ChangeLog) return;
        if (page.Table.IsVirtual || page.Table.IsExtension || page.Table.NoChangeLog)
            errors.Add(new(MetadataErrorCodes.InvalidChangeLogPart,
                $"Page '{page.ClrType.Name}' shows the change log of {page.Table.ClrType.Name}, which is {(page.Table.IsVirtual ? "a virtual table" : page.Table.IsExtension ? "a table extension" : "marked [NoChangeLog]")}; it has no change log.",
                page.Name));
        else if (page.Kind is not (PageKind.List or PageKind.Card))
            errors.Add(new(MetadataErrorCodes.InvalidChangeLogPart, $"Page '{page.ClrType.Name}' is a {page.Kind} page; only lists and cards show the change log FactBox.", page.Name));
    }

    private static void ValidatePublic(PageMetadata page, List<MetadataError> errors)
    {
        if (!page.IsPublic) return;
        void Error(string reason) => errors.Add(new(MetadataErrorCodes.InvalidPublicPage, $"Public page '{page.ClrType.Name}' {reason}.", page.Name));
        if (page.Kind is not (PageKind.Card or PageKind.List))
            Error($"is a {page.Kind} page; only a CardPage (a form to add a record) or a ListPage (read-only) can be public");
        if (page.Table.IsSetup)
            Error("shows a setup table");
        if (page.Actions.Count > 0)
            Error($"has actions ({string.Join(", ", page.Actions.Select(a => a.Name))})");
        if (page.Layout.Parts.Count > 0)
            Error("has subpages or FactBoxes");
        if (page.Layout.Attachments)
            Error("shows attachments");
        if (page.Layout.ChangeLog)
            Error("shows the change log");
        if (page.Kind == PageKind.List && (page.Layout.CardPageType is not null || page.Layout.EditableWhen is not null || page.DelayedInsert))
            Error("opens a card or edits rows; a public list is read-only");
    }

    /// <summary>The [EventSubscriber] methods of the type, validated: known target and parameters the dispatcher can fill.</summary>
    private static IEnumerable<SubscriberMetadata> CompileSubscribers(Type type, ExtensionMetadata extension, Dictionary<Type, TableMetadata> tables, Dictionary<Type, PageMetadata> pages, List<MetadataError> errors)
    {
        var methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<EventSubscriberAttribute>().Any())
            .OrderBy(m => m.MetadataToken);
        foreach (var method in methods)
        {
            var where = $"{type.FullName}.{method.Name}";
            if (!method.IsPublic || method.IsGenericMethodDefinition || type.IsAbstract && !method.IsStatic)
            {
                errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' must be a public, non-generic method of a concrete class (or static).", where));
                continue;
            }
            if (method.ReturnType != typeof(void) && method.ReturnType != typeof(Task) && method.ReturnType != typeof(ValueTask))
            {
                errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' must return void, Task or ValueTask.", where));
                continue;
            }
            foreach (var attribute in method.GetCustomAttributes<EventSubscriberAttribute>())
            {
                if (attribute.PageType is not null)
                {
                    if (CompileActionSubscriber(method, type, extension, attribute, pages, errors) is { } actionSubscriber)
                        yield return actionSubscriber;
                    continue;
                }
                TableMetadata? table = null;
                if (attribute.TableType is not null)
                {
                    if (attribute.TableType != typeof(TableEntity) && !tables.TryGetValue(attribute.TableType, out table))
                    {
                        errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' listens to {attribute.TableType.Name}, which is not an installed table.", where));
                        continue;
                    }
                    if (attribute.Field is not null)
                    {
                        if (attribute.Event is not (TableEvent.OnAfterValidate or TableEvent.OnBeforeValidate))
                        {
                            errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' names a field but listens to {attribute.Event}; only OnBeforeValidate and OnAfterValidate are per field.", where));
                            continue;
                        }
                        // By property name or by key ("Extension.Property"): table extension fields too.
                        if (table is not null && table.FindField(attribute.Field) is null && !table.AllFields.Any(f => f.Property.Name == attribute.Field))
                        {
                            errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' listens to field '{attribute.Field}' of {table.ClrType.Name}, which does not exist.", where));
                            continue;
                        }
                    }
                }

                var parameters = new List<SubscriberParameter>();
                Type? eventType = null;
                var valid = true;
                foreach (var parameter in method.GetParameters())
                {
                    var parameterType = parameter.ParameterType;
                    if (attribute.TableType is not null && typeof(TableEntity).IsAssignableFrom(parameterType))
                    {
                        if (!parameterType.IsAssignableFrom(attribute.TableType))
                        {
                            errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' receives a {parameterType.Name} but listens to {attribute.TableType.Name}.", where));
                            valid = false;
                            break;
                        }
                        parameters.Add(SubscriberParameter.Record);
                    }
                    else if (attribute.TableType is null && typeof(IIntegrationEvent).IsAssignableFrom(parameterType))
                    {
                        if (eventType is not null)
                        {
                            errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' receives two events; one per method.", where));
                            valid = false;
                            break;
                        }
                        eventType = parameterType;
                        parameters.Add(SubscriberParameter.Event);
                    }
                    else if (parameterType == typeof(string) && attribute.Event is TableEvent.OnAfterValidate or TableEvent.OnBeforeValidate) parameters.Add(SubscriberParameter.FieldName);
                    else if (parameterType == typeof(IDataContext)) parameters.Add(SubscriberParameter.Data);
                    else if (parameterType == typeof(ICurrentUser)) parameters.Add(SubscriberParameter.User);
                    else if (parameterType == typeof(CancellationToken)) parameters.Add(SubscriberParameter.CancellationToken);
                    else if (parameterType.IsInterface || (parameterType.IsClass && parameterType != typeof(string) && parameterType != typeof(object))) parameters.Add(SubscriberParameter.Service);
                    else
                    {
                        errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' has a parameter of type {parameterType.Name}, which the dispatcher cannot provide.", where));
                        valid = false;
                        break;
                    }
                }
                if (!valid) continue;
                if (attribute.TableType is null && eventType is null)
                {
                    errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' has no table and no IIntegrationEvent parameter: nothing to subscribe to.", where));
                    continue;
                }
                yield return new SubscriberMetadata(method, type, extension, attribute.TableType, attribute.Event, attribute.Field, eventType, parameters);
            }
        }
    }

    /// <summary>
    /// A page action subscriber: the installed page, one of its actions (its own or from a
    /// <c>[ExtendsPage]</c>) and parameters like the action's plus <see cref="PageActionEvent"/>.
    /// </summary>
    private static SubscriberMetadata? CompileActionSubscriber(MethodInfo method, Type type, ExtensionMetadata extension, EventSubscriberAttribute attribute, Dictionary<Type, PageMetadata> pages, List<MetadataError> errors)
    {
        var where = $"{type.FullName}.{method.Name}";
        SubscriberMetadata? Fail(string message)
        {
            errors.Add(new(MetadataErrorCodes.InvalidActionSubscriber, message, where));
            return null;
        }
        if (!pages.TryGetValue(attribute.PageType!, out var page))
            return Fail($"Subscriber '{method.Name}' listens to an action of {attribute.PageType!.Name}, which is not an installed page.");
        var action = page.Actions.FirstOrDefault(a => a.Name == attribute.ActionName);
        if (action is null)
            return Fail($"Subscriber '{method.Name}' listens to action '{attribute.ActionName}' of {page.ClrType.Name}, which has no such action.");
        if (attribute.Field is not null)
            return Fail($"Subscriber '{method.Name}' names a field but listens to an action.");
        var entityType = page.Table.ClrType;
        var parameters = new List<SubscriberParameter>();
        foreach (var parameter in method.GetParameters())
        {
            var parameterType = parameter.ParameterType;
            if (parameterType == typeof(ActionContext) || parameterType == typeof(ActionContext<>).MakeGenericType(entityType)) parameters.Add(SubscriberParameter.ActionContext);
            else if (parameterType == typeof(IQueryable<>).MakeGenericType(entityType)) parameters.Add(SubscriberParameter.Selection);
            else if (typeof(TableEntity).IsAssignableFrom(parameterType))
            {
                if (!parameterType.IsAssignableFrom(entityType))
                    return Fail($"Subscriber '{method.Name}' receives a {parameterType.Name} but the page shows {entityType.Name}.");
                parameters.Add(SubscriberParameter.Record);
            }
            else if (parameterType.IsAssignableFrom(typeof(PageActionEvent)) && parameterType != typeof(object)) parameters.Add(SubscriberParameter.Event);
            else if (parameterType == typeof(IDataContext)) parameters.Add(SubscriberParameter.Data);
            else if (parameterType == typeof(ICurrentUser)) parameters.Add(SubscriberParameter.User);
            else if (parameterType == typeof(CancellationToken)) parameters.Add(SubscriberParameter.CancellationToken);
            else if (typeof(IIntegrationEvent).IsAssignableFrom(parameterType))
                return Fail($"Subscriber '{method.Name}' receives a {parameterType.Name}; an action subscriber receives PageActionEvent.");
            else if (parameterType.IsInterface || (parameterType.IsClass && parameterType != typeof(string) && parameterType != typeof(object))) parameters.Add(SubscriberParameter.Service);
            else
                return Fail($"Subscriber '{method.Name}' has a parameter of type {parameterType.Name}, which the dispatcher cannot provide.");
        }
        return new SubscriberMetadata(method, type, extension, null, null, null, null, parameters, page.ClrType, action.Name, attribute.ActionEvent);
    }

    private static JobMetadata? CompileJob(Type type, ExtensionMetadata extension, List<JobMetadata> jobs, List<MetadataError> errors)
    {
        var attribute = type.GetCustomAttribute<JobAttribute>();
        if (attribute is null)
        {
            errors.Add(new(MetadataErrorCodes.InvalidJob, $"'{type.Name}' implements IJob and needs [Job(\"name\")].", type.FullName));
            return null;
        }
        if (!System.Text.RegularExpressions.Regex.IsMatch(attribute.Name, "^[A-Za-z][A-Za-z0-9_-]{0,79}$"))
        {
            errors.Add(new(MetadataErrorCodes.InvalidJob, $"Job name '{attribute.Name}' must be letters, digits, hyphens or underscores (at most 80).", type.FullName));
            return null;
        }
        if (jobs.Any(j => j.Extension.Id == extension.Id && j.Name.Equals(attribute.Name, StringComparison.OrdinalIgnoreCase)))
        {
            errors.Add(new(MetadataErrorCodes.InvalidJob, $"Job name '{attribute.Name}' is declared twice in extension '{extension.Id}'.", type.FullName));
            return null;
        }
        if (attribute.Cron is not null && attribute.Cron.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length != 5)
        {
            errors.Add(new(MetadataErrorCodes.InvalidJob, $"Job '{attribute.Name}' has cron '{attribute.Cron}'; five fields are expected (minute hour day month weekday).", type.FullName));
            return null;
        }
        // Job queue: declared parameters, retries and category.
        var parameters = new List<JobParameterMetadata>();
        foreach (var parameter in type.GetCustomAttributes<JobParameterAttribute>(inherit: false))
        {
            if (string.IsNullOrWhiteSpace(parameter.Name) || !System.Text.RegularExpressions.Regex.IsMatch(parameter.Name, "^[A-Za-z][A-Za-z0-9_-]{0,49}$"))
                errors.Add(new(MetadataErrorCodes.InvalidJobParameter, $"Job '{attribute.Name}' declares parameter '{parameter.Name}'; a name is letters, digits, hyphens or underscores (at most 50) and starts with a letter.", type.FullName));
            else if (parameters.Any(p => p.Name.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase)))
                errors.Add(new(MetadataErrorCodes.InvalidJobParameter, $"Job '{attribute.Name}' declares parameter '{parameter.Name}' twice.", type.FullName));
            else
                parameters.Add(new JobParameterMetadata(parameter.Name, parameter.Required, parameter.Description));
        }
        if (attribute.MaxAttempts < 1 || attribute.RerunDelaySeconds < 0 || attribute.TimeoutMinutes < 0)
            errors.Add(new(MetadataErrorCodes.InvalidJobRetry, $"Job '{attribute.Name}' needs MaxAttempts of at least 1 and RerunDelaySeconds and TimeoutMinutes that are not negative.", type.FullName));
        if (attribute.Category is { } category && !System.Text.RegularExpressions.Regex.IsMatch(category, "^[A-Z0-9][A-Z0-9-]{0,19}$"))
            errors.Add(new(MetadataErrorCodes.InvalidJobCategory, $"Job '{attribute.Name}' has category '{category}'; a category is upper-case letters, digits and hyphens (at most 20).", type.FullName));
        return new JobMetadata(type, attribute.Name, attribute.Caption ?? type.GetCustomAttribute<CaptionAttribute>()?.Key ?? attribute.Name, attribute.Cron, attribute.PerCompany, extension, attribute.TimeoutMinutes > 0 ? attribute.TimeoutMinutes : 60)
        {
            Parameters = parameters,
            MaxAttempts = Math.Max(1, attribute.MaxAttempts),
            RerunDelaySeconds = Math.Max(0, attribute.RerunDelaySeconds),
            Category = attribute.Category,
        };
    }

    /// <summary>DF0124: each <c>[IndirectPermission]</c> of the class and its methods names an installed table and some permission.</summary>
    private static void ValidateIndirectPermissions(Type type, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors)
    {
        var members = new List<MemberInfo> { type };
        members.AddRange(type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly));
        foreach (var member in members)
            foreach (var attribute in member.GetCustomAttributes<IndirectPermissionAttribute>(inherit: false))
            {
                var where = member == type ? type.Name : $"{type.Name}.{member.Name}";
                if (!tables.ContainsKey(attribute.Table))
                    errors.Add(new(MetadataErrorCodes.InvalidIndirectPermission, $"'{where}' declares [IndirectPermission] on {attribute.Table.Name}, which is not an installed table.", type.FullName));
                else if ((attribute.Permission & TablePermission.All) == TablePermission.None)
                    errors.Add(new(MetadataErrorCodes.InvalidIndirectPermission, $"'{where}' declares [IndirectPermission] on {attribute.Table.Name} without any permission.", type.FullName));
            }
    }

    private static PermissionSetMetadata? CompilePermissionSet(Type type, ExtensionMetadata extension, Dictionary<Type, TableMetadata> tables, Dictionary<Type, PageMetadata> pages,
        IReadOnlyList<ReportMetadata> reports, List<PermissionSetMetadata> declared, List<MetadataError> errors)
    {
        var attribute = type.GetCustomAttribute<PermissionSetAttribute>();
        if (attribute is null)
        {
            errors.Add(new(MetadataErrorCodes.InvalidPermissionSet, $"'{type.Name}' derives from PermissionSetDefinition and needs [PermissionSet(\"CODE\", \"Name\")].", type.FullName));
            return null;
        }
        var code = attribute.Code.Trim().ToUpperInvariant();
        if (code.Length is 0 or > 50 || code == "SUPER")
        {
            errors.Add(new(MetadataErrorCodes.InvalidPermissionSet, $"Permission set code '{attribute.Code}' is invalid (1 to 50 characters, not SUPER).", type.FullName));
            return null;
        }
        if (declared.Any(p => p.Code == code))
        {
            errors.Add(new(MetadataErrorCodes.InvalidPermissionSet, $"Permission set code '{code}' is declared twice.", type.FullName));
            return null;
        }
        PermissionSetLayout layout;
        try
        {
            layout = ((PermissionSetDefinition)Activator.CreateInstance(type)!).BuildLayout();
        }
        catch (Exception e)
        {
            errors.Add(new(MetadataErrorCodes.InvalidPermissionSet, $"'{type.Name}'.Build failed: {e.GetBaseException().Message}", type.FullName));
            return null;
        }
        var entries = new List<(TableMetadata, TablePermission)>();
        var valid = true;
        foreach (var entry in layout.Tables)
        {
            if (!tables.TryGetValue(entry.EntityType, out var table))
            {
                errors.Add(new(MetadataErrorCodes.InvalidPermissionSet, $"Permission set '{code}' grants {entry.EntityType.Name}, which is not an installed table.", type.FullName));
                valid = false;
                continue;
            }
            entries.Add((table, entry.Permission));
        }
        var indirect = new List<(TableMetadata, TablePermission)>();
        foreach (var entry in layout.IndirectTables)
        {
            if (!tables.TryGetValue(entry.EntityType, out var table))
            {
                errors.Add(new(MetadataErrorCodes.InvalidPermissionSet, $"Permission set '{code}' grants indirect permissions on {entry.EntityType.Name}, which is not an installed table.", type.FullName));
                valid = false;
                continue;
            }
            indirect.Add((table, entry.Permission));
        }
        if (layout.AllTables != TablePermission.None)
            entries.AddRange(tables.Values.Where(t => t.Extension.Id == extension.Id).Select(t => (t, layout.AllTables)));
        var pageEntries = new List<PageMetadata>();
        foreach (var pageType in layout.Pages)
        {
            if (!pages.TryGetValue(pageType, out var page))
            {
                errors.Add(new(MetadataErrorCodes.InvalidPermissionSet, $"Permission set '{code}' grants {pageType.Name}, which is not an installed page.", type.FullName));
                valid = false;
                continue;
            }
            pageEntries.Add(page);
        }
        if (layout.AllPages)
            pageEntries.AddRange(pages.Values.Where(p => p.Extension.Id == extension.Id));
        var reportEntries = new List<ReportMetadata>();
        foreach (var reportType in layout.Reports)
        {
            if (reports.FirstOrDefault(r => r.ClrType == reportType) is { } report)
                reportEntries.Add(report);
            else
            {
                errors.Add(new(MetadataErrorCodes.InvalidPermissionSet, $"Permission set '{code}' grants {reportType.Name}, which is not an installed report.", type.FullName));
                valid = false;
            }
        }
        if (layout.AllReports)
            reportEntries.AddRange(reports.Where(r => r.Extension.Id == extension.Id));
        if (!valid) return null;
        // Several entries on the same table add up.
        var merged = entries.GroupBy(e => e.Item1).Select(g => (g.Key, g.Aggregate(TablePermission.None, (acc, e) => acc | e.Item2))).ToList();
        var mergedIndirect = indirect.GroupBy(e => e.Item1).Select(g => (g.Key, g.Aggregate(TablePermission.None, (acc, e) => acc | e.Item2))).ToList();
        return new PermissionSetMetadata(type, code, attribute.Name, extension, merged, pageEntries.Distinct().ToList()) { Reports = [.. reportEntries.Distinct()], Indirect = mergedIndirect };
    }

    private static string Fingerprint(IEnumerable<ExtensionMetadata> extensions)
    {
        // The same assembly loaded twice (uninstall and reinstall a package) has the same MVID but different
        // types; the fingerprint includes the loaded instance so EF Core does not reuse a model with the old types.
        var text = string.Join(";", extensions.Select(e => $"{e.Id}@{e.Version}:{e.Assembly.ManifestModule.ModuleVersionId:N}:{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(e.Assembly):x}"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    private static bool IsNotNullReference(PropertyInfo property)
    {
        lock (NullabilityLock)
            return Nullability.Create(property).WriteState == NullabilityState.NotNull;
    }
}
