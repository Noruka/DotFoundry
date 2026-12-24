using System.Reflection;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>
/// Everything the runtime, the database and the UI know about the installed tables and pages. Immutable: installing an
/// extension compiles a new model and swaps the reference.
/// </summary>
public sealed class MetadataModel
{
    /// <summary>What the compiler found worth fixing but not blocking (<c>DF0187</c>), shown when validating a package.</summary>
    public IReadOnlyList<MetadataError> Warnings { get; internal set; } = [];

    internal MetadataModel(IReadOnlyList<ExtensionMetadata> extensions, IReadOnlyList<TableMetadata> tables, IReadOnlyList<PageMetadata> pages, string fingerprint,
        IReadOnlyList<WidgetMetadata>? widgets = null, IReadOnlyList<RoleCenterMetadata>? roleCenters = null, ExtensibilityMetadata? extensibility = null,
        IReadOnlyList<ReportMetadata>? reports = null)
    {
        Reports = reports ?? [];
        _reportsByName = Reports.ToDictionary(r => r.Name, StringComparer.Ordinal);
        Extensions = extensions;
        Tables = tables;
        Pages = pages;
        Widgets = widgets ?? [];
        RoleCenters = roleCenters ?? [];
        Fingerprint = fingerprint;
        extensibility ??= ExtensibilityMetadata.Empty;
        Subscribers = extensibility.Subscribers;
        Lifecycles = extensibility.Lifecycles;
        Jobs = extensibility.Jobs;
        PermissionSets = extensibility.PermissionSets;
        Startups = extensibility.Startups;
        RemovedTables = extensibility.RemovedTables;
        _tablesByType = tables.ToDictionary(t => t.ClrType);
        _pagesByName = pages.ToDictionary(p => p.Name, StringComparer.Ordinal);
        _widgetsByName = Widgets.ToDictionary(w => w.Name, StringComparer.Ordinal);
        _roleCentersByName = RoleCenters.ToDictionary(r => r.Name, StringComparer.Ordinal);
        _extensionsById = extensions.GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
    }

    private readonly Dictionary<string, ExtensionMetadata> _extensionsById;

    /// <summary>
    /// An icon of an installed extension, by its full name (<c>acme.customers:truck-trailer</c>); null for a built-in icon
    /// or one that no installed extension has.
    /// </summary>
    public ExtensionIcon? FindIcon(string? name)
    {
        if (name is null) return null;
        var colon = name.IndexOf(':');
        if (colon <= 0) return null;
        return _extensionsById.TryGetValue(name[..colon], out var extension) ? extension.Icons.GetValueOrDefault(name[(colon + 1)..]) : null;
    }

    private readonly Dictionary<Type, TableMetadata> _tablesByType;
    private readonly Dictionary<string, PageMetadata> _pagesByName;
    private readonly Dictionary<string, WidgetMetadata> _widgetsByName;
    private readonly Dictionary<string, RoleCenterMetadata> _roleCentersByName;
    private readonly Dictionary<string, ReportMetadata> _reportsByName;
    private IReadOnlyDictionary<Type, EnumMetadata> _enums = new Dictionary<Type, EnumMetadata>();

    /// <summary>The enums used by tables and the extensible enums of installed extensions, with their values in this environment.</summary>
    public IReadOnlyCollection<EnumMetadata> Enums => (IReadOnlyCollection<EnumMetadata>)_enums.Values;

    internal void SetEnums(IReadOnlyDictionary<Type, EnumMetadata> enums) => _enums = enums;

    /// <summary>The search groups the installed extensions declare (<see cref="UsageCategoryDefinition"/>).</summary>
    public IReadOnlyList<UsageCategoryMetadata> UsageCategories { get; internal set; } = [];

    /// <summary>The file storage providers the installed extensions declare (<see cref="DotFoundry.Files.FileStoreHandler"/>).</summary>
    public IReadOnlyList<FileStoreMetadata> FileStores { get; internal set; } = [];

    /// <summary>A file storage provider by its code (the handler's full type name), or null.</summary>
    public FileStoreMetadata? FindFileStore(string code) => FileStores.FirstOrDefault(s => s.Code == code);

    /// <summary>The values of an enum type in this environment (including those added by extensions); for one not compiled, its type's values.</summary>
    public EnumMetadata Enum(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return _enums.TryGetValue(type, out var found) ? found : EnumMetadata.Of(type);
    }

    /// <summary>The reports of the installed extensions.</summary>
    public IReadOnlyList<ReportMetadata> Reports { get; }

    /// <summary>A report by name (<see cref="Reports.ReportAttribute.Name"/>).</summary>
    public ReportMetadata? FindReport(string name) => _reportsByName.GetValueOrDefault(name);

    /// <summary>A report by class.</summary>
    public ReportMetadata? FindReport(Type reportType) => Reports.FirstOrDefault(r => r.ClrType == reportType);

    public IReadOnlyList<ExtensionMetadata> Extensions { get; }
    public IReadOnlyList<TableMetadata> Tables { get; }
    public IReadOnlyList<PageMetadata> Pages { get; }

    /// <summary>Home widget catalog: the widgets declared by all installed extensions.</summary>
    public IReadOnlyList<WidgetMetadata> Widgets { get; }

    /// <summary>Role Centers (home pages) declared by the installed extensions.</summary>
    public IReadOnlyList<RoleCenterMetadata> RoleCenters { get; }

    /// <summary>Fingerprint of the extensions and versions that make up the model; EF Core caches one model per fingerprint.</summary>
    public string Fingerprint { get; }

    /// <summary>Table and integration event subscribers of all extensions, in dependency and declaration order.</summary>
    public IReadOnlyList<SubscriberMetadata> Subscribers { get; }

    /// <summary>Install and upgrade steps (at most one per extension), in dependency order.</summary>
    public IReadOnlyList<LifecycleMetadata> Lifecycles { get; }

    /// <summary>Jobs declared by the extensions.</summary>
    public IReadOnlyList<JobMetadata> Jobs { get; }

    /// <summary>Permission sets declared in code.</summary>
    public IReadOnlyList<PermissionSetMetadata> PermissionSets { get; }

    /// <summary><c>IExtensionStartup</c> classes that register services, in dependency order.</summary>
    public IReadOnlyList<StartupMetadata> Startups { get; }

    /// <summary>Tables declared with <c>[Obsoleted(Removed)]</c>: the synchronizer drops them from the database.</summary>
    public IReadOnlyList<(string Schema, string Name)> RemovedTables { get; }

    /// <summary>Subscribers of a table event for the given table (including those subscribed to <see cref="TableEntity"/>, any table).</summary>
    public IEnumerable<SubscriberMetadata> SubscribersOf(Type entityType, Events.TableEvent tableEvent)
        => Subscribers.Where(s => s.Event == tableEvent && s.TableType is not null && s.TableType.IsAssignableFrom(entityType));

    /// <summary>Subscribers of a page action event.</summary>
    public IEnumerable<SubscriberMetadata> SubscribersOf(Type pageType, string actionName, Events.ActionEvent actionEvent)
        => Subscribers.Where(s => s.ActionEvent == actionEvent && s.PageType == pageType && s.ActionName == actionName);

    public IEnumerable<SubscriberMetadata> SubscribersOf(Type eventType)
        => Subscribers.Where(s => s.EventType is not null && s.EventType.IsAssignableFrom(eventType));

    public JobMetadata? FindJob(Type jobType) => Jobs.FirstOrDefault(j => j.ClrType == jobType);

    public TableMetadata Table(Type entityType) => _tablesByType.TryGetValue(entityType, out var table)
        ? table
        : throw new KeyNotFoundException($"{entityType.FullName} is not a table of the model.");

    public TableMetadata? FindTable(Type entityType) => _tablesByType.GetValueOrDefault(entityType);

    /// <summary>A page by its full type name.</summary>
    public PageMetadata? FindPage(string name) => _pagesByName.GetValueOrDefault(name);

    /// <summary>
    /// The list opened by the drill-down of a calculated field over <paramref name="table"/>: the one in
    /// <c>[Table(DrillDownPage = …)]</c> or, without it, the table's first list. Null if it has none.
    /// </summary>
    public PageMetadata? DrillDownPageFor(TableMetadata table)
        => DeclaredList(table, table.ClrType.GetCustomAttribute<DotFoundry.Tables.TableAttribute>()?.DrillDownPage) ?? FirstList(table);

    /// <summary>
    /// The list of the "Select from full list" dialog for a relation to <paramref name="table"/>: the one in
    /// <c>[Table(LookupPage = …)]</c>, the <c>DrillDownPage</c>, or the table's first list. Null if it has none.
    /// </summary>
    public PageMetadata? LookupPageFor(TableMetadata table)
        => DeclaredList(table, table.ClrType.GetCustomAttribute<DotFoundry.Tables.TableAttribute>()?.LookupPage) ?? DrillDownPageFor(table);

    private PageMetadata? DeclaredList(TableMetadata table, Type? page)
        => page is null ? null : Pages.FirstOrDefault(p => p.ClrType == page && p.Kind == PageKind.List && p.Table == table);

    private PageMetadata? FirstList(TableMetadata table) => Pages.FirstOrDefault(p => p.Kind == PageKind.List && p.Table == table);

    /// <summary>A widget by its full type name.</summary>
    public WidgetMetadata? FindWidget(string name) => _widgetsByName.GetValueOrDefault(name);

    /// <summary>A Role Center by its full type name.</summary>
    public RoleCenterMetadata? FindRoleCenter(string name) => _roleCentersByName.GetValueOrDefault(name);

    public static MetadataModel Empty { get; } = new([], [], [], "empty");
}
