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
/// Recorre los ensamblados de las extensiones, valida los atributos y produce el <see cref="MetadataModel"/>. Se ejecuta al
/// arrancar y cada vez que se instala una extensión; la validación de paquetes lo usa para rechazar un paquete antes de
/// cargarlo en el tenant.
/// </summary>
public static partial class MetadataCompiler
{
    /// <summary>Campos que aporta <see cref="TableEntity"/>, con sus ids fijos.</summary>
    /// <summary>Nombre físico del campo de empresa de las tablas por empresa (<see cref="TableAttribute.DataPerCompany"/>).</summary>
    public const string CompanyFieldName = "company_name";

    /// <summary>Longitud máxima del nombre de una empresa.</summary>
    public const int CompanyNameMaxLength = 30;

    private static readonly (string Property, string Id)[] SystemFields =
    [
        (nameof(TableEntity.SystemId), "system_id"),
        (nameof(TableEntity.SystemCreatedAt), "system_created_at"),
        (nameof(TableEntity.SystemCreatedBy), "system_created_by"),
        (nameof(TableEntity.SystemModifiedAt), "system_modified_at"),
        (nameof(TableEntity.SystemModifiedBy), "system_modified_by"),
    ];

    // NullabilityInfoContext no es seguro entre hilos (las pruebas compilan modelos en paralelo): un cerrojo por consulta.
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
        var typeNames = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        var removedTables = new List<(string Schema, string Name)>();

        // Las extensiones en orden de dependencias (y por nombre entre las que no dependen una de otra): así se registran los
        // servicios, se ejecutan los suscriptores y se funden las extensiones de tabla y de página en un orden estable.
        var ordered = OrderByDependencies(assemblies.Distinct().OrderBy(a => a.GetName().Name, StringComparer.Ordinal).ToList(), errors);

        foreach (var assembly in ordered)
        {
            // Sus traducciones (punto 17): los captions de la disposición se buscan en todo lo cargado.
            Translations.Load(assembly);
            var extension = ReadExtension(assembly, errors);
            if (extension is null) continue;
            extensions.Add(extension);

            foreach (var type in TableTypes(assembly))
            {
                if (!RegisterTypeName(type, assembly, typeNames, errors)) continue;
                if (type.GetCustomAttribute<ObsoletedAttribute>()?.State == ObsoleteState.Removed)
                {
                    var name = type.GetCustomAttribute<TableAttribute>()?.Name;
                    if (name is not null) removedTables.Add((extension.Schema, name));
                    continue;
                }
                var table = CompileTable(type, extension, errors);
                if (table is null) continue;
                tables.Add(table);
                tablesByType[type] = table;
            }
        }

        ValidateDependencies(extensions, errors);

        // Las extensiones de tabla, cuando ya existen todas las tablas: cada una es una tabla compañera de la que extiende.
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

        // Los enumerados, cuando ya están todas las tablas y extensiones: un ExtensibleEnum lleva los valores que le añaden
        // las demás extensiones instaladas (13/11/2026), y los filtros de lo que sigue ya los nombran.
        var enums = CompileEnums(extensions, tables, errors);

        // Las relaciones y los campos calculados se resuelven cuando ya existen todas las tablas, porque pueden apuntar a
        // una tabla de otra extensión (una de la que esta depende).
        foreach (var table in tables)
            ResolveRelations(table, tablesByType, errors);
        ResolveConditionalReferences(tables);
        foreach (var table in tables)
            ResolveNumberSeries(table, tablesByType, errors);
        // Los computed, cuando ya se conocen los FlowFields que puede usar una expresión Sql.
        foreach (var table in tables)
            ResolveComputed(table, errors);
        // Un FlowField suma o filtra en SQL: no puede apoyarse en un computed que solo existe en memoria.
        foreach (var field in tables.SelectMany(t => t.Fields).Where(f => f.Flow is not null))
        {
            var memory = new[] { field.Flow!.SourceField }.Concat(field.Flow.Filters.Select(f => f.SourceField)).FirstOrDefault(f => f is { IsInMemory: true });
            if (memory is not null)
                errors.Add(new(MetadataErrorCodes.MemoryComputedInQuery,
                    $"FlowField '{field.Owner.ClrType.Name}.{field.Property.Name}' uses '{memory.Owner.ClrType.Name}.{memory.Property.Name}', a computed field calculated in memory; a FlowField is calculated in SQL (use .Sql for that field).",
                    $"{field.Owner.ClrType.FullName}.{field.Property.Name}"));
        }

        // Las consultas (03/12/2026), cuando ya están todas las tablas con sus relaciones y calculados: cada una es la tabla de
        // solo lectura de su fila, y las páginas y los widgets la usan como cualquier otra.
        CompileQueries(extensions, tables, tablesByType, typeNames, errors);

        // Las páginas se compilan después para que puedan referenciar tablas de otra extensión.
        foreach (var extension in extensions)
        {
            foreach (var type in PageTypes(extension.Assembly))
            {
                if (!RegisterTypeName(type, extension.Assembly, typeNames, errors)) continue;
                var page = CompilePage(type, extension, tablesByType, errors);
                if (page is not null) pages.Add(page);
            }
        }

        // Y las acciones y las extensiones de página al final, porque una clase con [ExtendsPage] puede añadirlas a una
        // página de otra extensión.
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
        // Las subpáginas se validan cuando ya están todas las páginas: una ficha puede colocar una subpágina de otra extensión.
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
        // Las páginas API, también al final: sus partes son otras páginas API y sus acciones ya están compiladas.
        pages = CompileApis(pages, errors);

        // Los informes (13/11/2026), cuando ya están todas las tablas; después, los que cada página coloca con [PageReport].
        var reports = CompileReports(extensions, tablesByType, typeNames, errors);
        pages = CompilePageReports(pages, reports, errors);
        pagesByType = pages.ToDictionary(p => p.ClrType);

        foreach (var group in tables.GroupBy(t => (t.Schema, t.Name)).Where(g => g.Count() > 1))
            errors.Add(new(MetadataErrorCodes.DuplicateTableId, $"Table name '{group.Key.Schema}.{group.Key.Name}' is declared by {string.Join(", ", group.Select(t => t.ClrType.FullName))}."));

        // Los widgets y los Role Centers van al final: un Role Center puede colocar widgets de otra extensión.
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

        // Fase 3: suscriptores, pasos de instalación, jobs, conjuntos de permisos y registro de servicios.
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
            foreach (var host in extension.Assembly.GetCustomAttributes<DotFoundry.Http.OutboundHostAttribute>())
                if (!IsValidOutboundHost(host.Host.Trim()))
                    errors.Add(new(MetadataErrorCodes.InvalidOutboundHost, $"[assembly: OutboundHost(\"{host.Host}\")] is not a host name: write only the name (api.example.com) or *.example.com.", extension.Id));
            foreach (var type in types.Where(t => !t.IsAbstract && typeof(IExtensionStartup).IsAssignableFrom(t)))
            {
                if (type.GetConstructor(Type.EmptyTypes) is null)
                    errors.Add(new(MetadataErrorCodes.InvalidLifecycle, $"'{type.Name}' implements IExtensionStartup and needs a parameterless constructor.", type.FullName));
                else
                    startups.Add(new StartupMetadata(type, extension));
            }
        }

        ValidateVirtualTables(tables, pages, widgets, errors);
        AssignEnums(pages, enums);

        if (errors.Count > 0)
            throw new MetadataException(errors);

        var model = new MetadataModel(extensions, tables, pages, Fingerprint(extensions), widgets, roleCenters,
            new ExtensibilityMetadata(subscribers, lifecycles, jobs, permissionSets, startups, removedTables), reports);
        model.SetEnums(enums);
        return model;
    }

    /// <summary>
    /// Orden topológico por <see cref="ExtensionAttribute.Dependencies"/>; un ensamblado sin atributo o con una dependencia
    /// desconocida conserva su sitio (la que falta la explica <see cref="ValidateDependencies"/>). Un ciclo es <c>DF0292</c>.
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
                // El mismo ciclo se encuentra desde cada uno de sus miembros: se informa una vez.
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

    /// <summary>Las dependencias que se pueden leer; las mal escritas las explica <see cref="ReadExtension"/> (<c>DF0290</c>).</summary>
    private static IEnumerable<ExtensionDependency> DependenciesOf(Assembly assembly)
    {
        var attribute = assembly.GetCustomAttribute<ExtensionAttribute>();
        foreach (var text in attribute?.Dependencies ?? [])
        {
            if (ExtensionDependency.TryParse(text, out var dependency, out _) && !string.Equals(dependency.Id, attribute!.Id, StringComparison.OrdinalIgnoreCase))
                yield return dependency;
        }
    }

    /// <summary>Cada dependencia está en el modelo con la versión mínima que pide (<c>DF0291</c>).</summary>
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
            LicenseProduct = string.IsNullOrWhiteSpace(attribute.LicenseProduct) ? null : attribute.LicenseProduct.Trim(),
        };
    }

    private static IEnumerable<Type> TableTypes(Assembly assembly) =>
        SafeTypes(assembly).Where(t => t is { IsClass: true, IsAbstract: false } && typeof(TableEntity).IsAssignableFrom(t) && !typeof(TableExtension).IsAssignableFrom(t) && !typeof(DotFoundry.Queries.QueryRow).IsAssignableFrom(t));

    private static IEnumerable<Type> TableExtensionTypes(Assembly assembly) =>
        SafeTypes(assembly).Where(t => t is { IsClass: true, IsAbstract: false } && typeof(TableExtension).IsAssignableFrom(t));

    private static IEnumerable<Type> PageTypes(Assembly assembly) =>
        SafeTypes(assembly).Where(t => t is { IsClass: true, IsAbstract: false } && typeof(PageDefinition).IsAssignableFrom(t));

    private static IEnumerable<Type> WidgetTypes(Assembly assembly) =>
        SafeTypes(assembly).Where(t => t is { IsClass: true, IsAbstract: false } && typeof(Widget).IsAssignableFrom(t));

    private static IEnumerable<Type> RoleCenterTypes(Assembly assembly) =>
        SafeTypes(assembly).Where(t => t is { IsClass: true, IsAbstract: false } && typeof(RoleCenter).IsAssignableFrom(t));

    private static IEnumerable<Type> SafeTypes(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t is not null)!; }
    }

    private static bool RegisterTypeName(Type type, Assembly assembly, Dictionary<string, Assembly> typeNames, List<MetadataError> errors)
    {
        var name = type.FullName!;
        if (typeNames.TryGetValue(name, out var other))
        {
            errors.Add(new(MetadataErrorCodes.DuplicateTypeName, $"Type '{name}' exists in both '{other.GetName().Name}' and '{assembly.GetName().Name}'.", name));
            return false;
        }
        typeNames[name] = assembly;
        return true;
    }

    private static TableMetadata? CompileTable(Type type, ExtensionMetadata extension, List<MetadataError> errors)
    {
        var tableAttribute = type.GetCustomAttribute<TableAttribute>();
        if (tableAttribute is null)
        {
            errors.Add(new(MetadataErrorCodes.TableWithoutId, $"Table '{type.Name}' needs [Table(\"{Identifiers.ToSnakeCase(type.Name)}\")].", type.FullName));
            return null;
        }
        if (!Identifiers.IsValid(tableAttribute.Name))
            errors.Add(new(MetadataErrorCodes.InvalidId, $"Table name '{tableAttribute.Name}' must be snake_case (^[a-z][a-z0-9_]*$) and at most {Identifiers.MaxLength} characters.", type.FullName));

        var fields = new List<FieldMetadata>();
        // Una tabla virtual no tiene columnas: la empresa no tiene sentido y sus filas son las mismas en todas (15/10/2026).
        var isVirtual = tableAttribute.Type == TableType.Virtual;
        var dataPerCompany = tableAttribute.DataPerCompany && !isVirtual;
        if (dataPerCompany)
        {
            // La empresa va primero: encabeza la clave primaria (y su índice) en las tablas con clave propia.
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
        // Registro de cambios (20/11/2026): [NoChangeLog] en una tabla virtual no hace nada, sus filas no pasan por EF Core.
        var noChangeLog = type.GetCustomAttribute<NoChangeLogAttribute>() is not null;
        if (noChangeLog && isVirtual)
            errors.Add(new(MetadataErrorCodes.InvalidNoChangeLog, $"Table '{type.Name}' is virtual and has [NoChangeLog]; a virtual table is never in the change log.", type.FullName));

        // Sin [Key] la clave es SystemId, así que toda tabla tiene una. Con clave propia en una tabla por empresa, la
        // empresa entra en la clave: el mismo «No.» puede existir en dos empresas (SystemId ya es único por sí solo).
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
        // Una tabla de configuración tiene una sola fila: su clave es PrimaryKey (de SetupTable) y nada más (15/10/2026).
        if (typeof(SetupTable).IsAssignableFrom(type))
            foreach (var key in fields.Where(f => f.IsKey && !f.IsSystem && f.Property.DeclaringType != typeof(SetupTable)))
                errors.Add(new(MetadataErrorCodes.InvalidSetupTable, $"Field '{type.Name}.{key.Property.Name}' has [Key]; a setup table has one row and its key is always PrimaryKey.", $"{type.FullName}.{key.Property.Name}"));
        var autoIncrements = fields.Where(f => f.AutoIncrement).ToList();
        if (autoIncrements.Count > 1)
            errors.Add(new(MetadataErrorCodes.InvalidAutoIncrement, $"Table '{type.Name}' has {autoIncrements.Count} [AutoIncrement] fields ({string.Join(", ", autoIncrements.Select(f => f.Property.Name))}); only one is allowed.", type.FullName));

        if (!tableAttribute.CopyWithCompany && !dataPerCompany)
            errors.Add(new(MetadataErrorCodes.InvalidCopyWithCompany, $"Table '{type.Name}' has CopyWithCompany = false but is not per company ({(isVirtual ? "virtual" : "DataPerCompany = false")}); Copy company never copies it.", type.FullName));

        // Renombrar (03/12/2026): cambiar la clave de una fila guardada. Una tabla virtual, de configuración, con clave
        // autoincremental o sin clave propia (SystemId) no tiene una clave que el usuario pueda cambiar.
        var renameBlocker = isVirtual ? "is virtual"
            : typeof(SetupTable).IsAssignableFrom(type) ? "is a setup table"
            : autoIncrements.Any(f => f.IsKey) ? "has an [AutoIncrement] key"
            : fields.Any(f => f.IsKey && f.Name == "system_id") ? "has no [Key] (its key is SystemId)"
            : null;
        if (renameBlocker is not null && tableAttribute.AllowRenameDeclared && tableAttribute.AllowRename)
            errors.Add(new(MetadataErrorCodes.InvalidAllowRename, $"Table '{type.Name}' has AllowRename = true but {renameBlocker}; its records cannot be renamed.", type.FullName));

        return new TableMetadata(type, tableAttribute.Name, extension, type.GetCustomAttribute<CaptionAttribute>()?.Key ?? type.Name, fields, type.GetCustomAttribute<ObsoletedAttribute>()?.State, dataPerCompany,
            removedFields: removed) { IsVirtual = isVirtual, NoChangeLog = noChangeLog, CopyWithCompany = tableAttribute.CopyWithCompany, AllowRename = renameBlocker is null && tableAttribute.AllowRename, Indexes = CompileIndexes(type, tableAttribute.Name, fields, isVirtual, errors) };
    }

    /// <summary>Los campos declarados por la clase (propiedades públicas con [Field]); los <c>[Obsoleted(Removed)]</c> van a <paramref name="removed"/> en vez de al modelo.</summary>
    private static void CompileFields(Type type, List<FieldMetadata> fields, List<string> removed, List<MetadataError> errors)
    {
        var declared = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.DeclaringType != typeof(TableEntity) && p.DeclaringType != typeof(TableExtension) && p.GetIndexParameters().Length == 0 && p.CanRead && p.CanWrite);

        foreach (var property in declared)
        {
            if (property.GetCustomAttribute<NotMappedAttribute>() is not null) continue;
            var fieldAttribute = property.GetCustomAttribute<FieldAttribute>();
            // Un campo computed no tiene columna: sin [Field], su nombre es el de la propiedad (03/12/2026).
            var computed = property.GetCustomAttribute<ComputedAttribute>() is not null;
            if (fieldAttribute is null && computed)
                fieldAttribute = new FieldAttribute(Identifiers.ToSnakeCase(property.Name));
            if (fieldAttribute is null)
            {
                errors.Add(new(MetadataErrorCodes.FieldWithoutId, $"Field '{type.Name}.{property.Name}' needs [Field(\"{Identifiers.ToSnakeCase(property.Name)}\")].", $"{type.FullName}.{property.Name}"));
                continue;
            }
            if (!Identifiers.IsValid(fieldAttribute.Name))
                errors.Add(new(MetadataErrorCodes.InvalidId, $"Field name '{fieldAttribute.Name}' must be snake_case (^[a-z][a-z0-9_]*$) and at most {Identifiers.MaxLength} characters.", $"{type.FullName}.{property.Name}"));

            var obsolete = property.GetCustomAttribute<ObsoletedAttribute>()?.State;
            if (obsolete == ObsoleteState.Removed)
            {
                // La declaración se conserva una versión para que el sincronizador borre la columna; el campo ya no existe para nadie más.
                removed.Add(fieldAttribute.Name);
                continue;
            }

            var clrType = property.PropertyType;
            var underlying = Nullable.GetUnderlyingType(clrType) ?? clrType;
            if (!SupportedTypes.Contains(underlying) && !EnumMetadata.IsEnum(underlying))
                errors.Add(new(MetadataErrorCodes.UnsupportedFieldType, $"Field '{type.Name}.{property.Name}' has type {clrType.Name}, which is not a supported field type.", $"{type.FullName}.{property.Name}"));

            var isKey = property.GetCustomAttribute<KeyAttribute>() is not null;
            // Obligatorio si es clave, lleva [Required], es un valor no anulable o una referencia no anulable (string frente a string?).
            var isRequired = isKey || property.GetCustomAttribute<RequiredAttribute>() is not null
                || (clrType.IsValueType && Nullable.GetUnderlyingType(clrType) is null)
                || (!clrType.IsValueType && IsNotNullReference(property));
            // Autoincremental solo en la clave y en int (Shiruka, 11/10/2026): ni int?, ni long, ni fuera de la clave.
            var autoIncrement = property.GetCustomAttribute<AutoIncrementAttribute>() is not null;
            // Un campo FlowFilter no tiene columna: no es obligatorio y su tipo, anulable, es el de los valores que filtra.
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
            // Un documento JSON no es un valor que se compare entero: ni clave, ni relación, ni calculado (DF0113).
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
                fieldAttribute.Name,
                property.GetCustomAttribute<CaptionAttribute>()?.Key ?? property.Name,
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
    /// Las propiedades de campo (12/11/2026): <c>[MaxLength]</c>, <c>[NotBlank]</c>, <c>[MinValue]</c>/<c>[MaxValue]</c>,
    /// <c>[DecimalPlaces]</c> y <c>[BlankZero]</c>, comprobadas contra el tipo del campo (DF0130–DF0133). Lo que no encaja se
    /// descarta para que el resto del modelo siga compilando y se vean todos los errores.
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
    /// Una extensión de tabla: tabla compañera en el esquema de su extensión, con el nombre de la tabla extendida, clave
    /// <c>system_id</c> (el de la fila extendida), la empresa si la tabla extendida es por empresa, y los campos declarados.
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
        // La clave de un campo en la UI es «Extensión.Propiedad»: dos extensiones con el mismo nombre de clase se confundirían.
        foreach (var other in extended.Extensions.Where(e => e.ClrType.Name == type.Name))
            errors.Add(new(MetadataErrorCodes.InvalidTableExtension, $"'{type.FullName}' and '{other.ClrType.FullName}' extend {extended.ClrType.Name} with the same class name; rename one.", type.FullName));

        return new TableMetadata(type, name, extension, type.GetCustomAttribute<CaptionAttribute>()?.Key ?? type.Name, fields, type.GetCustomAttribute<ObsoletedAttribute>()?.State, extended.DataPerCompany,
            extends: extended, removedFields: removed) { Indexes = CompileIndexes(type, name, fields, isVirtual: false, errors) };
    }

    /// <summary>
    /// Las claves secundarias de la tabla (<see cref="IndexAttribute"/> y <see cref="UniqueAttribute"/>): sus campos son columnas
    /// de la propia tabla, sin repetirse, y no hay dos índices iguales; una tabla virtual no tiene índices (<c>DF0110</c>).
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
                if (field is null || !field.IsStored || field.IsSystem && name != nameof(TableEntity.SystemId))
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
    /// <c>ux_tabla_campos</c> (único) o <c>ix_tabla_campos</c>: el nombre del índice en PostgreSQL, que lo limita a 63 bytes; si
    /// no cabe, se recorta y lleva un resumen del nombre completo para no chocar con otro.
    /// </summary>
    public static string IndexName(string prefix, string table, string columns)
    {
        var name = $"{prefix}_{table}_{columns}";
        if (name.Length <= 63) return name;
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name)))[..8].ToLowerInvariant();
        return $"{name[..54]}_{hash}";
    }

    /// <summary>
    /// Rellena <see cref="FieldMetadata.NumberSeries"/>: el campo es de texto y de la clave, y apunta a un campo de texto de una
    /// tabla de configuración instalada (<c>DF0081</c>).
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

    /// <summary>Rellena <see cref="FieldMetadata.Relation"/> y <see cref="FieldMetadata.Flow"/> de los campos que llevan los atributos.</summary>
    private const string NoSeriesSchema = "dotfoundry";
    private const string NoSeriesTable = "no_series";
    private const string EmailAccountTable = "email_account";

    private static void ResolveRelations(TableMetadata table, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors)
    {
        foreach (var field in table.Fields.Where(f => !f.IsSystem))
        {
            var name = $"{table.ClrType.FullName}.{field.Property.Name}";
            var attributes = field.Property.GetCustomAttributes<TableRelationAttribute>().ToList();
            // [NoSeriesCode]: relación con la tabla de series de la plataforma (dotfoundry.no_series), si está en el modelo.
            if (attributes.Count == 0 && field.Property.GetCustomAttribute<NoSeriesCodeAttribute>() is not null
                && tables.Values.FirstOrDefault(t => t.Schema == NoSeriesSchema && t.Name == NoSeriesTable) is { } series)
                attributes.Add(new TableRelationAttribute(series.ClrType) { DisplayField = "Description" });
            // [EmailAccountCode] (03/12/2026): relación con los buzones de correo del entorno (dotfoundry.email_account).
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
    /// Las relaciones de un campo (03/12/2026): una sola sin <c>When</c> es simple (clave foránea); varias, o con <c>When</c>,
    /// son condicionales: se evalúan en orden y la de «si no» (sin <c>When</c>, como mucho una) va al final.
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
    /// Las condiciones de un <c>When</c> (sobre <paramref name="table"/>) o de un <c>Filter</c> (sobre la tabla relacionada):
    /// <c>Campo=filtro</c> separadas por comas; en un <c>Filter</c>, también <c>Campo=FIELD(Propiedad)</c> con el valor de la fila.
    /// Null si alguna está mal (el error ya está en <paramref name="errors"/>).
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

    /// <summary>Parte un texto de condiciones por las comas que no están entre comillas ni paréntesis.</summary>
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
    /// Las relaciones condicionales que apuntan a cada tabla, para impedir borrar una fila referenciada y arrastrar su clave al
    /// renombrarla (sin clave foránea, lo hace el framework).
    /// </summary>
    private static void ResolveConditionalReferences(List<TableMetadata> tables)
    {
        var references = tables.SelectMany(t => t.Fields.SelectMany(f => f.Relations.Where(r => r.IsConditional && !r.Table.IsVirtual).Select(r => new RelationReference(t, f, r))))
            .ToLookup(r => r.Relation.Table);
        foreach (var table in tables)
            table.ConditionalReferences = [.. references[table]];
    }

    /// <summary>
    /// Los campos computed de la tabla (03/12/2026): ejecuta su <c>IComputedFields&lt;T&gt;.Computed</c>, empareja cada definición
    /// con su campo <c>[Computed]</c> y comprueba las expresiones <c>Sql</c> (qué campos usan y que no formen un círculo).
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

        // Lo que usa cada expresión Sql: columnas, FlowFields y otros computed Sql, nunca lo que solo existe en memoria.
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

    /// <summary>Las propiedades de la fila que usa una expresión Sql, y si la fila se usa entera (pasada a un método).</summary>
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

        // La clave de negocio: la primaria sin la empresa, que en las tablas por empresa va delante y la pone la plataforma.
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

        // La clave de una tabla por empresa incluye la empresa: solo otra tabla por empresa (de la misma empresa) puede
        // apuntarla; una tabla compartida solo puede relacionarse con ella por SystemId. Una tabla virtual no tiene clave
        // foránea: su lookup busca en la empresa de la sesión (las opciones de una acción, por ejemplo).
        if (related.DataPerCompany && !table.DataPerCompany && !table.IsVirtual && target.Property.Name != nameof(TableEntity.SystemId))
        {
            errors.Add(new(MetadataErrorCodes.RelationAcrossCompanies, $"Field '{table.ClrType.Name}.{field.Property.Name}' relates to {related.ClrType.Name}.{target.Property.Name}, a per-company key, from a table that is not per company; relate to SystemId or make the table DataPerCompany.", name));
            return null;
        }

        // La columna admite null exactamente cuando el campo no es obligatorio (string? frente a string, int? frente a int).
        if (attribute.OnDelete == RelationDelete.SetNull && field.IsRequired)
        {
            errors.Add(new(MetadataErrorCodes.InvalidRelation, $"Field '{table.ClrType.Name}.{field.Property.Name}' uses OnDelete = SetNull but does not allow null.", name));
            return null;
        }

        // El nombre de la restricción identifica la relación en los errores de PostgreSQL (una clave que no existe, un borrado impedido).
        return new TableRelationMetadata(related, target, display, attribute.OnDelete, constraint);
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
            // También se filtra por un campo calculado de la tabla origen (el estado de la tarea de la que depende), pero de un
            // solo nivel: ese calculado no puede filtrar a su vez por otro calculado.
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
                // En una extensión de tabla, el campo es de la propia extensión o de la tabla que extiende.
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

    /// <summary>Si el campo calculado filtra su tabla origen por otro campo calculado (lo que no se admite en un segundo nivel).</summary>
    private static bool FiltersByCalculated(PropertyInfo property, FlowFieldAttribute flow)
        => property.GetCustomAttributes<FlowFilterAttribute>().Any(f => flow.Table.GetProperty(f.SourceField)?.GetCustomAttribute<FlowFieldAttribute>() is not null);

    /// <summary>Tipo que debe tener la propiedad de un campo calculado según el método y el campo origen.</summary>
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

    private static PageMetadata? CompilePage(Type type, ExtensionMetadata extension, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors)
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
            // Un FactBox, un diagrama o un calendario no traen árbol: se completa con sus grupos y subpáginas.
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

        // Excel (20/11/2026): acciones de lista; por defecto sí en las listas internas, y solo si se pide expresamente es un error en otra página.
        var listLike = definition.Kind is PageKind.List or PageKind.ListPart && pageAttribute?.Access is null or PageAccess.Internal;
        foreach (var named in type.GetCustomAttributesData().Where(a => a.AttributeType == typeof(PageAttribute)).SelectMany(a => a.NamedArguments))
            if (named.MemberName is nameof(PageAttribute.ExcelExport) or nameof(PageAttribute.ExcelImport) && named.TypedValue.Value is true && !listLike)
                errors.Add(new(MetadataErrorCodes.InvalidExcelPage, $"Page '{type.Name}' has {named.MemberName} = true, which is only allowed on an internal ListPage or ListPartPage (it is a {definition.Kind} page{(pageAttribute?.Access is PageAccess.Public or PageAccess.Embedded ? $", {pageAttribute.Access}" : "")}).", type.FullName));

        return new PageMetadata(type, type.FullName!, type.GetCustomAttribute<CaptionAttribute>()?.Key ?? type.Name, definition.Kind, table, extension, layout,
            pageAttribute?.Category ?? UsageCategory.None) { DelayedInsert = delayedInsert, Personalizable = definition.Kind != PageKind.Wizard && (pageAttribute?.Personalizable ?? true), ExcelExport = listLike && (pageAttribute?.ExcelExport ?? true), ExcelImport = listLike && (pageAttribute?.ExcelImport ?? true), IsPublic = pageAttribute?.Access == PageAccess.Public, IsEmbeddable = pageAttribute?.Access == PageAccess.Embedded, Variables = variables, HandlesRecords = HandlesRecords(type, table.ClrType), State = CompileState(type, errors),
            OnOpenPage = typeof(IOnOpenPage).IsAssignableFrom(type), OnNewRecord = Implements(type, typeof(IOnNewRecord<>)), OnQueryClosePage = Implements(type, typeof(IOnQueryClosePage<>)),
            Api = definition.Kind == PageKind.Api ? CompileApi(type, table, layout, errors) : null };
    }

    private static bool HandlesRecords(Type page, Type entity)
        => page.IsAssignableTo(typeof(IAfterGetRecord<>).MakeGenericType(entity)) || page.IsAssignableTo(typeof(IAfterGetRecords<>).MakeGenericType(entity));

    /// <summary>
    /// Las variables de la página (<see cref="PageVariableAttribute"/>) como campos de solo lectura, y las reglas: tipo admitido,
    /// nombre distinto de los campos de la tabla, solo de esta página, fuera del panel de filtros y calculadas por la página (DF0084).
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
                variables.Add(new FieldMetadata(property, Identifiers.ToSnakeCase(property.Name), property.GetCustomAttribute<CaptionAttribute>()?.Key ?? property.Name,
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

    /// <summary>Los métodos con [PageAction] de <paramref name="target"/>, validados contra la tabla de la página.</summary>
    private static IEnumerable<PageActionMetadata> CompileActions(Type target, PageMetadata page, Dictionary<Type, TableMetadata> tablesByType, List<MetadataError> errors)
    {
        var entityType = page.Table.ClrType;
        var contextType = typeof(ActionContext<>).MakeGenericType(entityType);
        var selectedType = typeof(IQueryable<>).MakeGenericType(entityType);
        var names = new HashSet<string>(StringComparer.Ordinal);
        // GetMethods no garantiza el orden de declaración; el token de metadatos sí.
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
                    // Las opciones que el usuario rellena antes de ejecutar: una tabla virtual sin origen.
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
                    parameters.Add(ActionParameter.Service); // Un servicio: lo resuelve la inyección de dependencias al ejecutar (fase 3).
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
            if (!string.IsNullOrEmpty(attribute.Icon) && !Identifiers.IsValidIcon(attribute.Icon))
            {
                errors.Add(new(MetadataErrorCodes.InvalidAction, $"Action '{method.Name}' has icon '{attribute.Icon}'; a Lucide icon name is lowercase words joined by hyphens.", where));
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
    /// Una tabla virtual no tiene tabla en PostgreSQL (<c>DF0100</c>): nada que necesite columnas, subconsultas o claves
    /// foráneas hacia ella, ni páginas que lean la tabla sin pasar por el servicio de tablas (API, diagramas, planificación, widgets).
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
    /// El método de una condición <c>Enabled</c>/<c>Visible</c> de una acción: público, de instancia, de la misma clase, sin
    /// sobrecargas, devuelve <c>bool</c> y recibe la entidad; solo en acciones de una fila (DF0083).
    /// </summary>
    private static MethodInfo? Condition(Type target, MethodInfo action, string? name, string what, Type entityType, ActionScope scope, string where, List<MetadataError> errors, out bool valid)
    {
        valid = true;
        if (name is null) return null;
        var candidates = target.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => m.Name == name).ToList();
        var method = candidates.Count == 1 ? candidates[0] : null;
        // 'bool M()' sirve para cualquier ámbito (un booleano de la página); 'bool M(T)' necesita la fila.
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
        return new WidgetMetadata(type, type.FullName!, type.GetCustomAttribute<CaptionAttribute>()?.Key ?? type.Name, widget.Kind, table, extension, layout);
    }

    /// <summary>Periodos, series, comparaciones y widgets de valor (DF0323–DF0325).</summary>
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

    /// <summary>Los filtros fijos con la sintaxis de filtros (<see cref="FilterOperator.Matches"/>) de un widget, un diagrama o una vista, contra el tipo de su campo (DF0082).</summary>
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
        // Colocación automática: de izquierda a derecha; lo que no cabe en la fila baja a la siguiente.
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
            placed.Add(new RoleCenterWidget(widget, column, row, columnSpan, rowSpan));
            // El cursor sigue detrás del último widget (también de uno fijado), como el flujo de un texto.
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

        return new RoleCenterMetadata(type, type.FullName!, type.GetCustomAttribute<CaptionAttribute>()?.Key ?? type.Name, extension, placed, type.GetCustomAttribute<ProfileAttribute>());
    }

    /// <summary>
    /// Un diagrama necesita un título que sea campo de la tabla, un campo clave (el declarado o la clave primaria si es de un
    /// solo campo) y, si lee los enlaces de otra tabla o de un campo padre, que esa tabla esté instalada y que los campos
    /// origen y destino tengan el tipo del campo clave.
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
    /// Calendario, kanban y Gantt (punto 5): cada campo declarado existe en la tabla y tiene el tipo que la vista sabe leer y
    /// escribir. Lo común (título, campos, color, filtros) con el código de cada tipo de página.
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

    /// <summary>El campo que identifica una tarea del Gantt para el padre y las dependencias: el declarado o la clave de negocio si es de un solo campo.</summary>
    public static FieldMetadata? GanttKey(TableMetadata table, GanttLayout gantt)
        => gantt.Key is { } key ? table.FindField(key) : table.BusinessKey.Count() == 1 ? table.BusinessKey.Single() : null;

    /// <summary>El campo que identifica un nodo en los enlaces: el declarado con <c>Key(...)</c> o la clave de negocio si es de un solo campo.</summary>
    public static FieldMetadata? DiagramKey(TableMetadata table, DiagramLayout diagram)
        => diagram.Key is { } key ? table.FindField(key) : table.BusinessKey.Count() == 1 ? table.BusinessKey.Single() : null;

    /// <summary>
    /// Una subpágina debe ser una página instalada de tipo FactBox o ListPart (en el contenido solo ListPart), y cada
    /// enlace debe unir un campo de su tabla con un campo de la tabla anfitriona del mismo tipo.
    /// </summary>
    /// <summary>
    /// Una lista con inserción en línea solo puede insertar si el usuario puede rellenar la clave: cada campo de
    /// <see cref="TableMetadata.KeyToFill"/> debe ser una columna editable o llegar por el enlace de la subpágina.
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
    /// <c>OpensCard</c>: la ficha es una <c>CardPage</c> instalada (no de configuración), la clave es un campo de la tabla de la
    /// lista con el tipo de la clave de la ficha (su clave primaria de un campo o <c>SystemId</c>) y la lista no declara además
    /// su propia ficha (<c>DF0111</c>).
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
            // Un FactBox o un ListPart caben en cualquier sitio (25/11/2026: también un FactBox en el contenido).
            if (partPage.Kind is not (PageKind.FactBox or PageKind.ListPart))
            {
                errors.Add(new(MetadataErrorCodes.InvalidPagePart, $"Page '{page.ClrType.Name}' places '{partPage.ClrType.Name}' as a {(part.Area == PartArea.Content ? "part" : "FactBox")}, but it is a {partPage.Kind} page (only FactBoxPage and ListPartPage go there).", page.Name));
                continue;
            }
            // Con FromPart, el lado anfitrión del enlace es la fila seleccionada de otra subpágina de la página.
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
            // Una subpágina con inserción en línea recibe del enlace parte de su clave (el «Document No.» de las líneas).
            if (partPage.DelayedInsert)
                ValidateDelayedInsert(partPage.ClrType.Name, partPage.Table, partPage.Layout, [.. part.Links.Select(l => l.PartProperty.Name)], page.Name, errors);
        }
    }

    /// <summary>
    /// Funde lo que una clase <see cref="PageExtension{TEntity}"/> con <see cref="ExtendsPageAttribute"/> añade a la página:
    /// columnas y campos junto a los que ya hay (<c>After</c>/<c>Before</c>), en un grupo o al final; grupos detrás del último
    /// grupo; filtros y subpáginas nuevos al final; y lo colocado con anclas en el árbol (<see cref="ExtendElements"/>). Una
    /// clase con [ExtendsPage] que solo tiene acciones no cambia la disposición.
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

        // Grupos, campos, subpáginas y lo colocado con anclas se funden en el árbol de la página (25/11/2026).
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

    /// <summary>Todo campo que la página muestra (columnas, grupos, filtros) es un campo de su tabla o de una extensión de tabla.</summary>
    private static void ValidateFields(PageMetadata page, List<MetadataError> errors)
    {
        var shown = page.Layout.Columns.Concat(page.Layout.Groups.SelectMany(g => g.Fields)).Concat(page.Layout.FilterFields);
        foreach (var field in shown)
        {
            if (page.FindField(field.Property) is null && !field.IsVariable)
                errors.Add(new(MetadataErrorCodes.PageWithoutTable, $"Page '{page.ClrType.Name}' shows '{field.Property.DeclaringType?.Name}.{field.Property.Name}', which is not a field of {page.Table.ClrType.Name}.", page.Name));
        }
        // Un campo FlowFilter no tiene valor que pintar: solo va en el panel de filtros.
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
    /// Los totales de una lista (<c>Total()</c>, <c>ShowCount()</c>): solo columnas numéricas de una lista o subpágina de lista,
    /// que no sean variables de página (DF0320).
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

    /// <summary><c>Hidden()</c> y <c>Locked()</c> (DF0321): no a la vez, y <c>Hidden()</c> nunca en la clave ni en un campo obligatorio.</summary>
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

    /// <summary>El visor de una lista (<c>Preview(campo)</c>): el campo es <c>[Media]</c> de la tabla de la página (DF0322).</summary>
    private static void ValidatePreview(PageMetadata page, List<MetadataError> errors)
    {
        if (page.Layout.Preview is not { } preview) return;
        if (page.IsPublic)
            errors.Add(new(MetadataErrorCodes.InvalidPreview, $"Page '{page.ClrType.Name}' is public and shows a file preview; public pages show no files.", page.Name));
        if (preview.Field is { } property && page.Table.FindField(property) is not { IsMedia: true })
            errors.Add(new(MetadataErrorCodes.InvalidPreview, $"Page '{page.ClrType.Name}' previews '{property.Name}', which is not a [Media] field of {page.Table.Name}.", page.Name));
    }

    /// <summary>
    /// Una página pública (sin sesión) es un formulario de alta o una lista de solo lectura, y nada más: sin acciones,
    /// subpáginas, FactBoxes ni adjuntos, y una lista sin ficha ni edición (DF0088).
    /// </summary>
    /// <summary>Una página incrustable (<c>PageAccess.Embedded</c>) es una ficha de un registro o un diagrama (DF0326).</summary>
    private static void ValidateEmbedded(PageMetadata page, List<MetadataError> errors)
    {
        if (!page.IsEmbeddable) return;
        if (page.Kind is not (PageKind.Card or PageKind.Diagram))
            errors.Add(new(MetadataErrorCodes.InvalidEmbeddedPage, $"Embedded page '{page.ClrType.Name}' is a {page.Kind} page; only a CardPage (one record) or a DiagramPage can be embedded.", page.Name));
        else if (page.Table.IsSetup)
            errors.Add(new(MetadataErrorCodes.InvalidEmbeddedPage, $"Embedded page '{page.ClrType.Name}' shows a setup table.", page.Name));
    }

    /// <summary>
    /// El FactBox del registro de cambios (<c>ChangeLog()</c>, 20/11/2026) solo en una lista o una ficha de una tabla que se
    /// registra: ni virtual, ni extensión de tabla, ni con <c>[NoChangeLog]</c> (DF0280).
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

    /// <summary>Los métodos con [EventSubscriber] del tipo, validados: destino conocido y parámetros que el despachador sabe rellenar.</summary>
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
                        // Por nombre de propiedad o por clave («Extensión.Propiedad»): también los campos de una extensión de tabla.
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
    /// Un suscriptor de acción de página (03/12/2026): la página instalada, una acción suya (propia o de un
    /// <c>[ExtendsPage]</c>) y parámetros como los de la acción más <see cref="PageActionEvent"/>.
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
        // Cola de trabajos (03/12/2026): parámetros declarados, reintentos y categoría.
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

    /// <summary>Un host de <c>[assembly: OutboundHost]</c>: un nombre DNS con al menos un punto, con <c>*.</c> delante como mucho (DF0127).</summary>
    public static bool IsValidOutboundHost(string host)
    {
        var name = host.StartsWith("*.", StringComparison.Ordinal) ? host[2..] : host;
        return name.Length is > 0 and <= 253 && name.Contains('.') && !name.Contains('*') && Uri.CheckHostName(name) == UriHostNameType.Dns
            && name.Split('.').All(label => label.Length is > 0 and <= 63);
    }

    /// <summary>DF0124: cada <c>[IndirectPermission]</c> de la clase y de sus métodos nombra una tabla instalada y algún permiso.</summary>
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
        // Varias entradas sobre la misma tabla se suman.
        var merged = entries.GroupBy(e => e.Item1).Select(g => (g.Key, g.Aggregate(TablePermission.None, (acc, e) => acc | e.Item2))).ToList();
        var mergedIndirect = indirect.GroupBy(e => e.Item1).Select(g => (g.Key, g.Aggregate(TablePermission.None, (acc, e) => acc | e.Item2))).ToList();
        return new PermissionSetMetadata(type, code, attribute.Name, extension, merged, pageEntries.Distinct().ToList()) { Reports = [.. reportEntries.Distinct()], Indirect = mergedIndirect };
    }

    private static string Fingerprint(IEnumerable<ExtensionMetadata> extensions)
    {
        // El mismo ensamblado cargado dos veces (desinstalar y volver a instalar un paquete) tiene el mismo MVID pero tipos
        // distintos; la huella lleva la instancia cargada para que EF Core no reutilice un modelo con los tipos viejos.
        var text = string.Join(";", extensions.Select(e => $"{e.Id}@{e.Version}:{e.Assembly.ManifestModule.ModuleVersionId:N}:{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(e.Assembly):x}"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    private static bool IsNotNullReference(PropertyInfo property)
    {
        lock (NullabilityLock)
            return Nullability.Create(property).WriteState == NullabilityState.NotNull;
    }
}
