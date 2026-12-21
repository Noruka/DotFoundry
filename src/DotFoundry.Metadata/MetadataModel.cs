using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Extensions;
using DotFoundry.Globalization;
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

/// <summary>The extensibility parts of the model, grouped to keep the constructor short.</summary>
public sealed record ExtensibilityMetadata(
    IReadOnlyList<SubscriberMetadata> Subscribers,
    IReadOnlyList<LifecycleMetadata> Lifecycles,
    IReadOnlyList<JobMetadata> Jobs,
    IReadOnlyList<PermissionSetMetadata> PermissionSets,
    IReadOnlyList<StartupMetadata> Startups,
    IReadOnlyList<(string Schema, string Name)> RemovedTables)
{
    public static ExtensibilityMetadata Empty { get; } = new([], [], [], [], [], []);
}

/// <summary>
/// A validated event subscriber: the method, the declaring class (created through dependency injection if the method is not
/// static), the event (a table event with its table and optionally its field, or an integration event with the event
/// type) and how each parameter is filled.
/// </summary>
public sealed record SubscriberMetadata(
    MethodInfo Method,
    Type TargetType,
    ExtensionMetadata Extension,
    Type? TableType,
    Events.TableEvent? Event,
    string? Field,
    Type? EventType,
    IReadOnlyList<SubscriberParameter> Parameters,
    Type? PageType = null,
    string? ActionName = null,
    Events.ActionEvent? ActionEvent = null)
{
    /// <summary>Whether it runs protected (<see cref="Events.EventSubscriberAttribute.Isolated"/>).</summary>
    public bool Isolated { get; init; }
}

/// <summary>What each subscriber parameter receives.</summary>
public enum SubscriberParameter
{
    /// <summary>The row of the table event.</summary>
    Record,
    /// <summary>The integration event object.</summary>
    Event,
    /// <summary>The name of the validated field (<c>OnAfterValidate</c>).</summary>
    FieldName,
    Data,
    User,
    CancellationToken,
    /// <summary>A service, resolved through dependency injection.</summary>
    Service,
    /// <summary>The selection of the subscribed action (<c>IQueryable&lt;T&gt;</c>).</summary>
    Selection,
    /// <summary>The <c>ActionContext</c> of the subscribed action.</summary>
    ActionContext,
}

/// <summary>An extension's install and upgrade step.</summary>
public sealed record LifecycleMetadata(Type ClrType, ExtensionMetadata Extension);

/// <summary>A job declared by an extension; <see cref="Id"/> is unique across the platform (<c>extension:name</c>).</summary>
public sealed record JobMetadata(Type ClrType, string Name, string Caption, string? Cron, bool PerCompany, ExtensionMetadata Extension, int TimeoutMinutes = 60)
{
    private readonly string _caption = Caption;

    /// <summary>The caption in the user's language (<see cref="Translations"/>); <see cref="SourceCaption"/> is the one in code.</summary>
    public string Caption { get => Translations.Of(ClrType.Assembly, _caption); init => _caption = value; }

    /// <summary>The caption in code, in English: the key for translations and addresses.</summary>
    public string SourceCaption => _caption;

    public string Id => $"{Extension.Id}:{Name}";

    /// <summary>The parameters declared with <c>[JobParameter]</c>.</summary>
    public IReadOnlyList<JobParameterMetadata> Parameters { get; init; } = [];

    /// <summary>Initial values for new job queue entries: attempts, delay between them and category.</summary>
    public int MaxAttempts { get; init; } = 1;

    public int RerunDelaySeconds { get; init; } = 60;

    public string? Category { get; init; }
}

/// <summary>A job parameter (<c>[JobParameter]</c>).</summary>
public sealed record JobParameterMetadata(string Name, bool Required, string? Description);

/// <summary>A permission set declared in code, resolved against the model's tables and pages.</summary>
public sealed record PermissionSetMetadata(
    Type ClrType,
    string Code,
    string Name,
    ExtensionMetadata Extension,
    IReadOnlyList<(TableMetadata Table, Security.TablePermission Permission)> Tables,
    IReadOnlyList<PageMetadata> Pages)
{
    /// <summary>The reports it allows to run.</summary>
    public IReadOnlyList<ReportMetadata> Reports { get; init; } = [];

    /// <summary>Indirect permissions per table.</summary>
    public IReadOnlyList<(TableMetadata Table, Security.TablePermission Permission)> Indirect { get; init; } = [];
}

/// <summary>A class that registers its extension's services.</summary>
public sealed record StartupMetadata(Type ClrType, ExtensionMetadata Extension);

public sealed record ExtensionMetadata(string Id, string Name, string Schema, Version Version, Assembly Assembly, IReadOnlyList<ExtensionDependency> Dependencies)
{
    /// <summary>The extension's own icons (<c>Icons/*.svg</c>), sanitized, by file name.</summary>
    public IReadOnlyDictionary<string, ExtensionIcon> Icons { get; init; } = new Dictionary<string, ExtensionIcon>();

    /// <summary>The publisher's telemetry endpoint (<c>ExtensionAttribute.Telemetry</c>), or null if it declares none.</summary>
    public Uri? Telemetry { get; init; }

    /// <summary>The headers for <see cref="Telemetry"/> (<c>ExtensionAttribute.TelemetryHeaders</c>), by name.</summary>
    public IReadOnlyDictionary<string, string> TelemetryHeaders { get; init; } = new Dictionary<string, string>();
}

public sealed class TableMetadata
{
    internal TableMetadata(Type clrType, string name, ExtensionMetadata extension, string caption, IReadOnlyList<FieldMetadata> fields, ObsoleteState? obsolete, bool dataPerCompany = true,
        TableMetadata? extends = null, IReadOnlyList<string>? removedFields = null)
    {
        ClrType = clrType;
        Name = name;
        Extension = extension;
        SourceCaption = caption;
        Fields = fields;
        Obsolete = obsolete;
        DataPerCompany = dataPerCompany;
        Extends = extends;
        RemovedFields = removedFields ?? [];
        PrimaryKey = fields.Where(f => f.IsKey).ToList();
        _fieldsByProperty = fields.ToDictionary(f => f.Property.Name, StringComparer.Ordinal);
        foreach (var field in fields) field.Owner = this;
        _extensions = [];
        if (extends is not null) extends.AddExtension(this);
    }

    private readonly List<TableMetadata> _extensions;

    /// <summary>For a companion table (<see cref="ExtendsTableAttribute"/>), the table it extends; null for a regular table.</summary>
    public TableMetadata? Extends { get; }

    /// <summary>Whether this table is another table's companion (its fields are shown as part of that table).</summary>
    public bool IsExtension => Extends is not null;

    /// <summary>The companion tables that add fields to this one, in dependency order.</summary>
    public IReadOnlyList<TableMetadata> Extensions => _extensions;

    /// <summary>Physical names of fields declared with <c>[Obsoleted(Removed)]</c>: the synchronizer drops their columns.</summary>
    public IReadOnlyList<string> RemovedFields { get; }

    private void AddExtension(TableMetadata extension)
    {
        _extensions.Add(extension);
        foreach (var field in extension.Fields.Where(f => !f.IsSystem))
            _fieldsByKey[field.Key] = field;
    }

    private readonly Dictionary<string, FieldMetadata> _fieldsByKey = new(StringComparer.Ordinal);

    /// <summary>Own fields plus those added by table extensions (without their system fields), in that order.</summary>
    public IEnumerable<FieldMetadata> AllFields => Fields.Concat(_extensions.SelectMany(e => e.Fields.Where(f => !f.IsSystem)));

    /// <summary>Fields calculated in the query (FlowFields and <c>Sql</c> computed fields), own and from extensions.</summary>
    public IEnumerable<FieldMetadata> AllFlowFields => AllFields.Where(f => f.IsSqlCalculated);

    /// <summary>A field by key (<see cref="FieldMetadata.Key"/>): own or from a table extension; null if it does not exist.</summary>
    public FieldMetadata? FindField(string key)
        => _fieldsByProperty.TryGetValue(key, out var own) ? own : _fieldsByKey.GetValueOrDefault(key);

    /// <summary>The field for a property of the table or one of its extensions, or null.</summary>
    public FieldMetadata? FindField(PropertyInfo property)
    {
        if (property.DeclaringType!.IsAssignableFrom(ClrType))
            return _fieldsByProperty.GetValueOrDefault(property.Name);
        return _extensions.FirstOrDefault(e => property.DeclaringType.IsAssignableFrom(e.ClrType))?.Fields.FirstOrDefault(f => f.Property.Name == property.Name);
    }

    /// <summary><see cref="MediaAttribute"/> fields, own and from extensions: storage cleanup checks which files they reference.</summary>
    public IEnumerable<FieldMetadata> MediaFields => AllFields.Where(f => f.IsMedia);

    /// <summary>The table's identifier in permissions and files: <c>schema.table</c>.</summary>
    public string QualifiedName => $"{Schema}.{Name}";

    /// <summary>
    /// Fields with a simple relation (a single one, without <c>When</c>), with or without a foreign key. Conditional
    /// relations are in <see cref="FieldMetadata.Relations"/>.
    /// </summary>
    public IEnumerable<FieldMetadata> Relations => Fields.Where(f => f.Relation is not null);

    /// <summary>
    /// Fields whose relations the framework checks on save: conditional ones, those without a foreign key and those whose
    /// <c>Where</c> the foreign key does not cover.
    /// </summary>
    public IReadOnlyList<FieldMetadata> CheckedRelations { get; internal set; } = [];

    /// <summary>
    /// Relations from other tables that point to this one without a foreign key (conditional, or to a field that is not
    /// unique): the framework blocks deleting a referenced row and propagates the new key on rename.
    /// </summary>
    public IReadOnlyList<RelationReference> ConditionalReferences { get; internal set; } = [];

    /// <summary>
    /// Whether a saved row's key can be changed (<see cref="TableAttribute.AllowRename"/>; never on a virtual or setup table,
    /// one with an auto-increment key, or one without its own key).
    /// </summary>
    public bool AllowRename { get; internal init; }

    /// <summary>
    /// Fields calculated in the query: FlowFields and <c>Sql</c> computed fields
    /// (<see cref="ComputedAttribute"/>); not in the database, computed in the same query as the row.
    /// </summary>
    public IEnumerable<FieldMetadata> FlowFields => Fields.Where(f => f.IsSqlCalculated);

    /// <summary>
    /// Computed fields calculated in memory after reading the rows (<c>Value</c>, <c>ValueAsync</c>, <c>Batch</c>),
    /// in the order the table defines them.
    /// </summary>
    public IReadOnlyList<FieldMetadata> MemoryComputedFields { get; internal set; } = [];

    /// <summary>
    /// The field rules and change reactions of the table (<see cref="IValidations{TEntity}"/>) followed by those of its table
    /// extensions, in dependency order. Always on the table itself, never on a companion table.
    /// </summary>
    public IReadOnlyList<FieldValidation> Validations { get; internal set; } = [];

    /// <summary>Fields that exist as a column (all except calculated and FlowFilter fields).</summary>
    public IEnumerable<FieldMetadata> StoredFields => Fields.Where(f => f.IsStored);

    /// <summary>FlowFilter fields, own and from extensions: the "Filter totals by" section of the filter pane.</summary>
    public IEnumerable<FieldMetadata> FlowFilterFields => AllFields.Where(f => f.IsFlowFilter);

    public bool HasFlowFields => Fields.Any(f => f.IsSqlCalculated);

    private readonly Dictionary<string, FieldMetadata> _fieldsByProperty;

    public Type ClrType { get; }

    /// <summary>Physical table name in PostgreSQL; also its stable identifier.</summary>
    public string Name { get; }
    public string Schema => Extension.Schema;
    public ExtensionMetadata Extension { get; }
    /// <summary>The caption in the user's language (<see cref="Translations"/>); <see cref="SourceCaption"/> is the one in code.</summary>
    public string Caption => Translations.Of(ClrType.Assembly, SourceCaption);

    /// <summary>The caption in code, in English: the translation key.</summary>
    public string SourceCaption { get; }
    public IReadOnlyList<FieldMetadata> Fields { get; }
    public IReadOnlyList<FieldMetadata> PrimaryKey { get; }
    public ObsoleteState? Obsolete { get; }

    /// <summary>
    /// The table has the <c>company_name</c> system column (<see cref="CompanyField"/>): each company sees only its rows and
    /// new rows are assigned to the current company.
    /// </summary>
    public bool DataPerCompany { get; }

    /// <summary>The <c>company_name</c> system field, only on per-company tables.</summary>
    public FieldMetadata? CompanyField => DataPerCompany ? _fieldsByProperty.GetValueOrDefault(nameof(TableEntity.CompanyName)) : null;

    /// <summary>The primary key without the company: the fields the developer declared with <c>[Key]</c> (or SystemId).</summary>
    public IEnumerable<FieldMetadata> BusinessKey => PrimaryKey.Where(f => f != CompanyField);

    /// <summary>
    /// Key fields that must be filled before inserting a row: those in <see cref="BusinessKey"/> except SystemId (set by the
    /// framework) and the auto-increment field (set by PostgreSQL).
    /// </summary>
    public IEnumerable<FieldMetadata> KeyToFill => BusinessKey.Where(f => !f.IsSystem && !f.AutoIncrement && f.NumberSeries is null && !(IsSetup && f.Property.Name == nameof(SetupTable.PrimaryKey)));

    /// <summary>
    /// A table without a PostgreSQL table (<see cref="TableType.Virtual"/>): its rows come from a <see cref="TableSource{TEntity}"/>
    /// and the table service filters, sorts and pages them in memory. Not part of the EF Core model or the synchronizer.
    /// </summary>
    public bool IsVirtual { get; internal init; }

    /// <summary>
    /// The declarative query this table is the row of (<c>QueryDefinition&lt;TRow&gt;</c>), or null for a table. A query has no
    /// PostgreSQL table and is not in the EF Core model: the data layer builds its rows with a single SQL statement over its
    /// source tables, and it is read-only.
    /// </summary>
    public QueryMetadata? Query { get; internal set; }

    /// <summary>Whether it is a query row (<see cref="Query"/>).</summary>
    public bool IsQuery => Query is not null;

    /// <summary>Whether it has a PostgreSQL table: neither virtual nor a query.</summary>
    public bool IsStored => !IsVirtual && !IsQuery;

    /// <summary>
    /// Whether "Copy company" copies its rows (<see cref="TableAttribute.CopyWithCompany"/>, true by default). Only applies to a
    /// per-company table; a table extension follows the table it extends.
    /// </summary>
    public bool CopyWithCompany { get; internal init; } = true;

    /// <summary>Whether the table has <see cref="NoChangeLogAttribute"/>.</summary>
    public bool NoChangeLog { get; internal init; }

    /// <summary>
    /// Whether changes to its rows go to the change log: every PostgreSQL table without <c>[NoChangeLog]</c>. A table extension
    /// follows the table it extends (its fields are logged as that table's).
    /// </summary>
    public bool IsChangeLogged => IsStored && !NoChangeLog && (Extends?.IsChangeLogged ?? true);

    /// <summary>The declared secondary keys (<see cref="IndexAttribute"/>, <see cref="UniqueAttribute"/>), without the company.</summary>
    public IReadOnlyList<IndexMetadata> Indexes { get; internal init; } = [];

    /// <summary>A single-row setup table (<see cref="SetupTable"/>): its key is always the empty string.</summary>
    public bool IsSetup => typeof(SetupTable).IsAssignableFrom(ClrType);

    /// <summary>Whether every field in <see cref="KeyToFill"/> has a value; a new row is not inserted before (empty text counts as no value).</summary>
    public bool IsKeyComplete(TableEntity entity) => KeyToFill.All(k => k.GetValue(entity) is { } value && value is not "");

    /// <summary>A field by key: the property name, or <c>Extension.Property</c> if a table extension adds it.</summary>
    public FieldMetadata Field(string key) => FindField(key)
        ?? throw new KeyNotFoundException($"{ClrType.Name} has no field '{key}'.");

    /// <summary>The field of a property of the table or one of its extensions (what a page declares).</summary>
    public FieldMetadata Field(PropertyInfo property) => FindField(property)
        ?? throw new KeyNotFoundException($"{ClrType.Name} has no field '{property.DeclaringType?.Name}.{property.Name}'.");
}

public sealed record FieldMetadata(
    PropertyInfo Property,
    string Name,
    string Caption,
    Type ClrType,
    bool IsKey,
    bool IsRequired,
    int? MaxLength,
    bool IsSystem,
    ObsoleteState? Obsolete)
{
    private readonly string _caption = Caption;

    /// <summary>The caption in the user's language (<see cref="Translations"/>); <see cref="SourceCaption"/> is the one in code.</summary>
    public string Caption { get => Translations.Of(Property.DeclaringType?.Assembly, _caption); init => _caption = value; }

    /// <summary>The caption in code, in English: the key for translations and addresses.</summary>
    public string SourceCaption => _caption;

    /// <summary>The field's tooltip (<c>[ToolTip]</c>) in the user's language, or null; <see cref="SourceToolTip"/> is the one in code.</summary>
    public string? ToolTip => SourceToolTip is { } text ? Translations.Of(Property.DeclaringType?.Assembly, text) : null;

    /// <summary>The <c>[ToolTip]</c> text in code, in English (the translation key), or null.</summary>
    public string? SourceToolTip { get; init; }

    /// <summary>
    /// The simple relation to another table (a single one, without <c>When</c>), or null. Set by the compiler once all tables
    /// exist. A field with conditional relations has null here: its relation depends on the row (<c>RelationChecks.RelationFor</c>).
    /// </summary>
    public TableRelationMetadata? Relation { get; internal set; }

    /// <summary>
    /// All the field's relations in evaluation order (the fallback one last); one if simple, none if the field has no relation.
    /// </summary>
    public IReadOnlyList<TableRelationMetadata> Relations { get; internal set; } = [];

    /// <summary>Whether table extensions may add relation branches to this field (<c>Extensible()</c>).</summary>
    public bool RelationsExtensible { get; internal set; }

    /// <summary>
    /// Whether the field has conditional relations (<c>When</c>): with no foreign key, the relation depends on the row
    /// (<c>RelationChecks.RelationFor</c> in the data layer).
    /// </summary>
    public bool HasConditionalRelations => Relations.Count > 0 && Relation is null;

    private EnumMetadata? _enum;

    /// <summary>
    /// The field's values if it is an enum (a C# <c>enum</c> or an <see cref="ExtensibleEnum{T}"/>), including those added by
    /// extensions installed in the environment; null otherwise. Set by the compiler.
    /// </summary>
    public EnumMetadata? Enum
    {
        get => _enum ??= EnumMetadata.IsEnum(ClrType) ? EnumMetadata.Of(ClrType) : null;
        internal set => _enum = value;
    }

    /// <summary>How it is calculated if it is a calculated field, or null if it is a column.</summary>
    public FlowFieldMetadata? Flow { get; internal set; }

    /// <summary>The number series that assigns the field's value on insert (<see cref="NumberSeriesAttribute"/>), or null.</summary>
    public NumberSeriesMetadata? NumberSeries { get; internal set; }

    /// <summary>How it is calculated if it is a computed field (<see cref="ComputedAttribute"/>); set by the compiler.</summary>
    public ComputedMetadata? Computed { get; internal set; }

    /// <summary>Whether the field has <see cref="ComputedAttribute"/>.</summary>
    public bool IsComputed { get; init; }

    /// <summary>A calculated field (FlowField or computed) is neither edited nor stored.</summary>
    public bool IsCalculated => Flow is not null || IsComputed;

    /// <summary>
    /// The tables that must be read to calculate the field: a FlowField's source and, for a <c>Sql</c> computed field, the
    /// sources of the FlowFields it uses. Users who cannot read them do not see the value (it stays uncalculated).
    /// </summary>
    public IEnumerable<TableMetadata> CalculationSources()
    {
        if (Flow is { } flow)
            yield return flow.Source;
        if (Computed is { Kind: ComputedKind.Sql } computed)
            foreach (var dependency in computed.Dependencies)
                foreach (var source in dependency.CalculationSources())
                    yield return source;
    }

    /// <summary>Calculated in the query (FlowField or <c>Sql</c> computed): projected with the row and sortable and filterable.</summary>
    public bool IsSqlCalculated => Flow is not null || Computed?.Kind == ComputedKind.Sql;

    /// <summary>
    /// Its value only exists in memory, after reading the row: a page variable or a non-<c>Sql</c> computed field.
    /// It cannot be sorted or filtered.
    /// </summary>
    public bool IsInMemory => IsVariable || IsComputed && Flow is null && Computed?.Kind != ComputedKind.Sql;

    /// <summary>FlowFilter field (<see cref="FlowFilterFieldAttribute"/>): a filter for calculated fields, with no column or value of its own.</summary>
    public bool IsFlowFilter { get; init; }

    /// <summary>Whether the field is a table column (not calculated, FlowFilter or page variable).</summary>
    public bool IsStored => Flow is null && !IsComputed && !IsFlowFilter && !IsVariable;

    /// <summary>
    /// A page variable (<see cref="Pages.PageVariableAttribute"/>): not part of the table; the page computes its per-row value
    /// on load (<see cref="Pages.IAfterGetRecord{TEntity}"/>) and it is stored with the row (<see cref="TableEntity.PageVariable"/>).
    /// </summary>
    public bool IsVariable { get; init; }

    /// <summary>
    /// Auto-increment field (<see cref="AutoIncrementAttribute"/>): always part of the key and of type <c>int</c>; PostgreSQL
    /// assigns its value on insert, so it is not editable and not required for a new row's key to be complete.
    /// </summary>
    public bool AutoIncrement { get; init; }

    /// <summary>
    /// <see cref="MediaAttribute"/> field: a <c>Guid?</c> holding the id of a file in the environment's storage
    /// (<c>dotfoundry.stored_file</c>); the UI uploads it, previews it and links to its download.
    /// </summary>
    public bool IsMedia { get; init; }

    /// <summary>
    /// Whether a list's search box can search the field: stored and of type text, number, date, boolean or enum. Calculated,
    /// <c>[Media]</c>, JSON, variable and FlowFilter fields cannot (a subquery per row and column would be expensive, or there
    /// is no value to compare).
    /// </summary>
    public bool IsSearchable
    {
        get
        {
            if (IsCalculated || IsVariable || IsFlowFilter || IsJson || IsMedia)
                return false;
            var type = Nullable.GetUnderlyingType(ClrType) ?? ClrType;
            return type == typeof(string) || type == typeof(bool) || type == typeof(int) || type == typeof(long) || type == typeof(short)
                || type == typeof(decimal) || type == typeof(double) || type == typeof(float) || type == typeof(DateOnly)
                || type == typeof(DateTime) || type == typeof(DateTimeOffset) || EnumMetadata.IsEnum(type);
        }
    }

    /// <summary>Whether the field has <see cref="NoChangeLogAttribute"/>: its changes do not go to the change log.</summary>
    public bool NoChangeLog { get; init; }

    /// <summary>
    /// Whether the field's changes go to the change log: a non-system column without <c>[NoChangeLog]</c>, in a logged table
    /// (<see cref="TableMetadata.IsChangeLogged"/>).
    /// </summary>
    public bool IsChangeLogged => IsStored && !IsSystem && !NoChangeLog;

    /// <summary>
    /// A <c>jsonb</c> field (of type <see cref="System.Text.Json.JsonDocument"/>): a JSON document shaped as the extension
    /// wants. Filtered and sorted by a key path, <c>Field/key/subkey</c> (<c>TableQuery.JsonPath</c> in DotFoundry.Data).
    /// </summary>
    public bool IsJson => (Nullable.GetUnderlyingType(ClrType) ?? ClrType) == typeof(System.Text.Json.JsonDocument);

    /// <summary>Stores the code of a platform user (<see cref="UserCodeAttribute"/>).</summary>
    public bool IsUserCode { get; init; }

    /// <summary>The text cannot be empty (<see cref="NotBlankAttribute"/>). Checked by <see cref="FieldRules"/>.</summary>
    public bool NotBlank { get; init; }

    /// <summary><c>[Secret]</c>: encrypted in the database, excluded from the API, Excel and the change log.</summary>
    public bool IsSecret { get; init; }

    /// <summary>Minimum value (<see cref="MinValueAttribute"/>) converted to the field's type, or null.</summary>
    public IComparable? MinValue { get; init; }

    /// <summary>Maximum value (<see cref="MaxValueAttribute"/>) converted to the field's type, or null.</summary>
    public IComparable? MaxValue { get; init; }

    /// <summary>Minimum decimals when displaying and maximum when saving (<see cref="DecimalPlacesAttribute"/>), or null.</summary>
    public FieldDecimals? DecimalPlaces { get; init; }

    /// <summary>The UI shows 0 as blank (<see cref="BlankZeroAttribute"/>).</summary>
    public bool BlankZero { get; init; }

    /// <summary>The table that declares the field: the table itself, or the companion if a table extension adds it. Set by the model.</summary>
    public TableMetadata Owner { get; internal set; } = null!;

    /// <summary>Whether a table extension adds the field (it lives in the companion table).</summary>
    public bool IsExtensionField => Owner.IsExtension;

    /// <summary>
    /// The field's identifier in filters, sorting and UI columns: the property name, or <c>Extension.Property</c> when a table
    /// extension adds it (two extensions may repeat a property name).
    /// </summary>
    public string Key => IsExtensionField ? $"{Owner.ClrType.Name}.{Property.Name}" : Property.Name;

    /// <summary>The field's value in the row: from the row itself, or from its extension row if it is an added field.</summary>
    public object? GetValue(TableEntity entity) => IsVariable
        ? entity.PageVariable(Property.Name) ?? (ClrType.IsValueType && Nullable.GetUnderlyingType(ClrType) is null ? Activator.CreateInstance(ClrType) : null)
        : Property.GetValue(IsExtensionField ? entity.Extension(Owner.ClrType) : entity);

    public void SetValue(TableEntity entity, object? value)
    {
        if (IsVariable) entity.SetPageVariable(Property.Name, value);
        else Property.SetValue(IsExtensionField ? entity.Extension(Owner.ClrType) : entity, value);
    }
}

/// <summary>The field's decimals (<see cref="DecimalPlacesAttribute"/>): at least <c>Min</c> when displaying, rounded to <c>Max</c> when saving.</summary>
public sealed record FieldDecimals(int Min, int Max)
{
    /// <summary>The .NET format with those decimals: <c>#,##0.00###</c> for 2:5.</summary>
    public string Format => Max == 0 ? "#,##0" : "#,##0." + new string('0', Min) + new string('#', Max - Min);

    /// <summary>The same format without a thousands separator, for an input control: <c>0.00###</c>.</summary>
    public string InputFormat => Format[4..];
}

/// <summary>
/// A secondary key (<see cref="IndexAttribute"/>): its PostgreSQL name and its fields in order. On a per-company table the
/// actual index starts with <c>company_name</c>; a unique index ignores rows with an empty or null text field.
/// </summary>
public sealed record IndexMetadata(string Name, IReadOnlyList<FieldMetadata> Fields, bool Unique);

/// <summary>Where a numbered field's series comes from: the text field of the setup table that stores its code.</summary>
public sealed record NumberSeriesMetadata(TableMetadata Setup, FieldMetadata SetupField);

/// <summary>
/// A field's relation to a table (<see cref="TableRelationAttribute"/> or a branch of <see cref="ITableRelations{TEntity}"/>),
/// resolved against the model.
/// </summary>
public sealed record TableRelationMetadata(
    TableMetadata Table,
    FieldMetadata Field,
    FieldMetadata? DisplayField,
    RelationDelete OnDelete,
    string ConstraintName)
{
    /// <summary>When it applies: a <c>Func&lt;TRow, bool&gt;</c> over the row holding the field; null means always.</summary>
    public LambdaExpression? When { get; init; }

    /// <summary><see cref="When"/> compiled, for the row being edited.</summary>
    public Func<TableEntity, bool>? WhenTest { get; init; }

    /// <summary>The row's fields <see cref="When"/> reads.</summary>
    public IReadOnlyList<FieldMetadata> WhenFields { get; init; } = [];

    /// <summary>
    /// Which rows of <see cref="Table"/> can be selected: a <c>Func&lt;TRow, TTarget, bool&gt;</c>; null means all. It is
    /// split into <see cref="Filters"/> (simple comparisons) and <see cref="Residual"/> (the rest).
    /// </summary>
    public LambdaExpression? Where { get; init; }

    /// <summary>The parts of <see cref="Where"/> that compare one field of the related table with a constant or a row field.</summary>
    public IReadOnlyList<RelationCondition> Filters { get; init; } = [];

    /// <summary>The parts of <see cref="Where"/> that are not simple comparisons (<c>||</c>, <c>Contains</c>…), or null.</summary>
    public LambdaExpression? Residual { get; init; }

    /// <summary>The row's fields <see cref="Where"/> reads.</summary>
    public IReadOnlyList<FieldMetadata> WhereFields { get; init; } = [];

    /// <summary>
    /// The row fields that, with <see cref="Field"/>, form the related table's key (<c>(x, v) =&gt; v.ItemNo == x.No</c>
    /// for a key <c>(ItemNo, Code)</c>): the foreign key includes them, in the order of the key.
    /// </summary>
    public IReadOnlyList<(FieldMetadata Row, FieldMetadata Target)> KeyFields { get; init; } = [];

    /// <summary>
    /// Whether the key is shown next to the display field; false only when there is a display field.
    /// </summary>
    public bool ShowKey { get; init; } = true;

    /// <summary>Whether the relation is one of several or has <c>When</c>: it has no foreign key and the framework checks it.</summary>
    public bool IsConditional { get; init; }

    /// <summary>The value is offered in the dropdown but not checked (<c>LookupOnly()</c>).</summary>
    public bool LookupOnly { get; init; }

    /// <summary>
    /// Whether one row at most has the value: the target is the primary key, <c>SystemId</c>, or the rest of the key comes
    /// from <see cref="KeyFields"/>.
    /// </summary>
    public bool IsUnique { get; init; }

    /// <summary>Whether it is a PostgreSQL foreign key: a simple, checked relation to a unique target of a stored table.</summary>
    public bool HasForeignKey => !IsConditional && !LookupOnly && IsUnique && Table.IsStored;

    /// <summary>Whether the framework checks the value on save: no foreign key, or a <c>Where</c> beyond the key.</summary>
    public bool IsChecked => !LookupOnly && !Table.IsVirtual
        && (!HasForeignKey || Residual is not null || Filters.Count > KeyFields.Count);

    /// <summary>
    /// Whether the framework blocks deleting a referenced row: there is no foreign key doing it and <see cref="OnDelete"/>
    /// is not <see cref="RelationDelete.None"/>.
    /// </summary>
    public bool ChecksDelete => !LookupOnly && !Table.IsVirtual && !HasForeignKey && OnDelete != RelationDelete.None;
}

/// <summary>
/// A simple part of a relation's <c>Where</c>: the related table's <see cref="Field"/> compared (<see cref="Operator"/>:
/// <c>Equal</c>, <c>NotEqual</c>, <c>LessThan</c>…) with the constant <see cref="Value"/> or with the row's field
/// <see cref="From"/>.
/// </summary>
public sealed record RelationCondition(FieldMetadata Field, ExpressionType Operator, object? Value, FieldMetadata? From)
{
    public override string ToString()
    {
        var symbol = Operator switch
        {
            ExpressionType.Equal => "=", ExpressionType.NotEqual => "<>", ExpressionType.LessThan => "<",
            ExpressionType.LessThanOrEqual => "<=", ExpressionType.GreaterThan => ">", _ => ">=",
        };
        return From is null ? $"{Field.Property.Name}{symbol}{Value ?? "''"}" : $"{Field.Property.Name}{symbol}FIELD({From.Property.Name})";
    }
}

/// <summary>A field of <see cref="Source"/> with a relation without foreign key to the table that holds this reference.</summary>
public sealed record RelationReference(TableMetadata Source, FieldMetadata Field, TableRelationMetadata Relation);

/// <summary>
/// How a computed field is calculated: the <see cref="Sql"/> expression, which the query translates, or code that runs in
/// memory (<see cref="Value"/>, <see cref="ValueAsync"/>, <see cref="Batch"/>). <see cref="Dependencies"/> are the fields the
/// <c>Sql</c> expression uses (for permissions and cycle detection); for in-memory ones they are unknown.
/// </summary>
public sealed class ComputedMetadata
{
    public required ComputedKind Kind { get; init; }
    public LambdaExpression? Sql { get; init; }
    public Func<TableEntity, object?>? Value { get; init; }
    public Func<TableEntity, DotFoundry.Pages.RecordContext, Task<object?>>? ValueAsync { get; init; }
    public Func<IReadOnlyList<TableEntity>, DotFoundry.Pages.RecordContext, Task<IReadOnlyDictionary<TableEntity, object?>>>? Batch { get; init; }

    /// <summary>Position in the table's definition: in-memory fields are calculated in this order.</summary>
    public int Order { get; init; }

    public IReadOnlyList<FieldMetadata> Dependencies { get; internal set; } = [];
}

/// <summary>How a FlowField (<see cref="ComputedKind.Flow"/>) is calculated, resolved against the model.</summary>
public sealed record FlowFieldMetadata(
    FlowMethod Method,
    TableMetadata Source,
    FieldMetadata? SourceField,
    IReadOnlyList<FlowFilterMetadata> Filters);

/// <summary>
/// A FlowField condition: <c>SourceField == Field</c> of this table, <c>SourceField</c> compared with
/// <see cref="Constant"/> by <see cref="Operator"/> (or in it, with <see cref="In"/>), or <c>SourceField</c> matches
/// <see cref="Filter"/> (filter syntax). With a FlowFilter <see cref="Field"/>, the filter is that field's value in the query
/// (<c>FlowScope</c>).
/// </summary>
public sealed record FlowFilterMetadata(FieldMetadata SourceField, FieldMetadata? Field, object? Constant, string? Filter = null)
{
    /// <summary>How <see cref="SourceField"/> is compared with <see cref="Constant"/>: <c>Equal</c>, <c>NotEqual</c>, <c>LessThan</c>…</summary>
    public System.Linq.Expressions.ExpressionType Operator { get; init; } = System.Linq.Expressions.ExpressionType.Equal;

    /// <summary><see cref="Constant"/> is a list of values and the source field must be one of them.</summary>
    public bool In { get; init; }
}

/// <summary>
/// A search group declared by an extension (<see cref="UsageCategoryDefinition"/>). Its identity (<see cref="Name"/>) is the
/// full type name.
/// </summary>
public sealed record UsageCategoryMetadata(Type ClrType, string SourceCaption, ExtensionMetadata Extension)
{
    public string Name => ClrType.FullName!;

    /// <summary>The caption in the user's language.</summary>
    public string Caption => Translations.Of(ClrType.Assembly, SourceCaption);
}

/// <summary>
/// A file storage provider declared by an extension (<see cref="DotFoundry.Files.FileStoreHandler"/>). Its identity
/// (<see cref="Code"/>) is the full type name.
/// </summary>
public sealed record FileStoreMetadata(Type ClrType, string SourceCaption, ExtensionMetadata Extension, Type? SettingsType, IReadOnlyList<FileStoreSettingMetadata> Settings)
{
    public string Code => ClrType.FullName!;

    /// <summary>The caption in the user's language.</summary>
    public string Caption => Translations.Of(ClrType.Assembly, SourceCaption);
}

/// <summary>The type of a file storage provider setting.</summary>
public enum FileStoreSettingType
{
    Text,
    Boolean,
    Integer,
    BigInteger,
    Decimal,
}

/// <summary>One setting of a file storage provider: a public property of its settings type.</summary>
public sealed record FileStoreSettingMetadata(System.Reflection.PropertyInfo Property, string SourceCaption, FileStoreSettingType Type, bool Secret, bool Required, int Order)
{
    public string Name => Property.Name;

    /// <summary>The caption in the user's language.</summary>
    public string Caption => Translations.Of(Property.DeclaringType!.Assembly, SourceCaption);
}

public sealed record PageMetadata(
    Type ClrType,
    string Name,
    string Caption,
    PageKind Kind,
    TableMetadata Table,
    ExtensionMetadata Extension,
    PageLayout Layout,
    UsageCategory Category = UsageCategory.None)
{
    private readonly string _caption = Caption;

    /// <summary>The caption in the user's language (<see cref="Translations"/>); <see cref="SourceCaption"/> is the one in code.</summary>
    public string Caption { get => Translations.Of(ClrType.Assembly, _caption); init => _caption = value; }

    /// <summary>The caption in code, in English: the key for translations and addresses.</summary>
    public string SourceCaption => _caption;

    /// <summary>What the page is for (<see cref="PageAttribute.AboutText"/>) in the user's language, or null.</summary>
    public string? AboutText => SourceAboutText is { } text ? Translations.Of(ClrType.Assembly, text) : null;

    /// <summary>The <see cref="PageAttribute.AboutText"/> in code, in English (the translation key), or null.</summary>
    public string? SourceAboutText { get; init; }

    /// <summary>The extension's own search group (<see cref="PageAttribute.CategoryType"/>), or null.</summary>
    public UsageCategoryMetadata? CustomCategory { get; init; }

    /// <summary>Shows up in search (Ctrl+K) only if it has a usage category, built-in or the extension's own.</summary>
    public bool Searchable => Category != UsageCategory.None || CustomCategory is not null;

    /// <summary>
    /// Delayed insert (<see cref="PageAttribute.DelayedInsert"/>): on a list, "New" adds a line in the grid; on a card, the new
    /// record is inserted when leaving it rather than when its key is complete.
    /// </summary>
    public bool DelayedInsert { get; init; }

    /// <summary>Whether users and profiles can personalize the page (<see cref="PageAttribute.Personalizable"/>, true by default).</summary>
    public bool Personalizable { get; init; } = true;

    /// <summary>Whether the list offers "Export to Excel" (<see cref="PageAttribute.ExcelExport"/>): internal lists and list parts only.</summary>
    public bool ExcelExport { get; init; }

    /// <summary>Whether the list offers "Import from Excel" (<see cref="PageAttribute.ExcelImport"/>); insert or modify permission is also required.</summary>
    public bool ExcelImport { get; init; }

    /// <summary>Also served without a session at <c>/{tenant}/{environment}/public/{page}</c> (<see cref="PageAccess.Public"/>).</summary>
    public bool IsPublic { get; init; }

    /// <summary>Whether the page can be opened embedded with a signed link (<see cref="PageAccess.Embedded"/>).</summary>
    public bool IsEmbeddable { get; init; }

    /// <summary>On an API page, what it publishes through OData (<see cref="ApiPageAttribute"/>); null otherwise.</summary>
    public ApiMetadata? Api { get; init; }

    /// <summary>The page variables (<see cref="PageVariableAttribute"/>), as read-only fields that are not part of the table.</summary>
    public IReadOnlyList<FieldMetadata> Variables { get; init; } = [];

    /// <summary>Whether the page computes something per row on load (<see cref="IAfterGetRecord{TEntity}"/> or <see cref="IAfterGetRecords{TEntity}"/>).</summary>
    public bool HandlesRecords { get; init; }

    /// <summary>The page state properties (<see cref="PageStateAttribute"/>), copied between instances.</summary>
    public IReadOnlyList<PropertyInfo> State { get; init; } = [];

    /// <summary>Whether the page implements <see cref="IOnOpenPage"/>.</summary>
    public bool OnOpenPage { get; init; }

    /// <summary>Whether the page implements <see cref="IOnNewRecord{TEntity}"/>.</summary>
    public bool OnNewRecord { get; init; }

    /// <summary>Whether the page implements <see cref="IOnQueryClosePage{TEntity}"/>.</summary>
    public bool OnQueryClosePage { get; init; }

    /// <summary>What a page column or field shows: a table field (or a table extension's) or a page variable.</summary>
    public FieldMetadata? FindField(PropertyInfo property)
        => property.DeclaringType?.IsAssignableTo(typeof(PageDefinition)) == true
            ? Variables.FirstOrDefault(v => v.Property.Name == property.Name)
            : Table.FindField(property);

    public FieldMetadata Field(PropertyInfo property) => FindField(property)
        ?? throw new KeyNotFoundException($"{ClrType.Name} shows no field '{property.DeclaringType?.Name}.{property.Name}'.");

    /// <summary>Whether the page or its fields have <c>Editable</c> rules, which are checked on save.</summary>
    public bool HasEditableRules => Layout.EditableWhen is not null
        || Layout.Columns.Concat(Layout.Groups.SelectMany(g => g.Fields)).Any(f => f.EditableWhen is not null);

    /// <summary>The page actions in declaration order: the class's own, then those added with <see cref="ExtendsPageAttribute"/>.</summary>
    public IReadOnlyList<PageActionMetadata> Actions { get; init; } = [];

    /// <summary>The <c>[ExtendsPage]</c> classes that add something to this page (its page extensions), in compilation order.</summary>
    public IReadOnlyList<Type> ExtendedBy { get; init; } = [];

    /// <summary>
    /// The page's field rules and change reactions (<see cref="IPageValidations{TEntity}"/>) followed by those of its page
    /// extensions: they run only when the user changes a field on this page, after the table's.
    /// </summary>
    public IReadOnlyList<FieldValidation> Validations { get; init; } = [];

    public PageActionMetadata? FindAction(string name) => Actions.FirstOrDefault(a => a.Name == name);

    /// <summary>The reports placed on the page with <see cref="Reports.PageReportAttribute"/>.</summary>
    public IReadOnlyList<PageReportMetadata> Reports { get; init; } = [];
}

/// <summary>A catalog widget: its type, the table it reads (null for link widgets) and what it declared in <c>Build</c>.</summary>
public sealed record WidgetMetadata(
    Type ClrType,
    string Name,
    string Caption,
    WidgetKind Kind,
    TableMetadata? Table,
    ExtensionMetadata Extension,
    WidgetLayout Layout)
{
    private readonly string _caption = Caption;

    /// <summary>The caption in the user's language (<see cref="Translations"/>); <see cref="SourceCaption"/> is the one in code.</summary>
    public string Caption { get => Translations.Of(ClrType.Assembly, _caption); init => _caption = value; }

    /// <summary>The caption in code, in English: the key for translations and addresses.</summary>
    public string SourceCaption => _caption;
}

/// <summary>A widget placed on a Role Center, with complete position and size.</summary>
public sealed record RoleCenterWidget(WidgetMetadata Widget, int Column, int Row, int ColumnSpan, int RowSpan);

/// <summary>A Role Center: its default layout and, if declared, the profile that opens it.</summary>
public sealed record RoleCenterMetadata(
    Type ClrType,
    string Name,
    string Caption,
    ExtensionMetadata Extension,
    IReadOnlyList<RoleCenterWidget> Widgets,
    ProfileAttribute? Profile)
{
    private readonly string _caption = Caption;

    /// <summary>The caption in the user's language (<see cref="Translations"/>); <see cref="SourceCaption"/> is the one in code.</summary>
    public string Caption { get => Translations.Of(ClrType.Assembly, _caption); init => _caption = value; }

    /// <summary>The caption in code, in English: the key for translations and addresses.</summary>
    public string SourceCaption => _caption;
}

/// <summary>
/// A compiled declarative query: its data items in order (the first one is the <c>From</c>), its columns (the row's
/// fields), the filter fields applied before grouping, the column filters (applied after) and the sort order with its limit.
/// </summary>
public sealed class QueryMetadata
{
    public QueryMetadata(Type definition, IReadOnlyList<QueryDataItemMetadata> dataItems, IReadOnlyList<QueryColumnMetadata> columns,
        IReadOnlyList<QueryFilterFieldMetadata> filterFields, IReadOnlyList<QueryFieldFilter> having, IReadOnlyList<(FieldMetadata Column, bool Descending)> order, int? top)
    {
        Definition = definition;
        DataItems = dataItems;
        Columns = columns;
        FilterFields = filterFields;
        Having = having;
        Order = order;
        Top = top;
    }

    /// <summary>The <c>QueryDefinition&lt;TRow&gt;</c> class.</summary>
    public Type Definition { get; }
    public IReadOnlyList<QueryDataItemMetadata> DataItems { get; }
    public IReadOnlyList<QueryColumnMetadata> Columns { get; }
    public IReadOnlyList<QueryFilterFieldMetadata> FilterFields { get; }
    public IReadOnlyList<QueryFieldFilter> Having { get; }
    public IReadOnlyList<(FieldMetadata Column, bool Descending)> Order { get; }
    public int? Top { get; }

    /// <summary>Whether any column is a total: then the <c>Group</c> columns group (<c>GROUP BY</c>).</summary>
    public bool IsGrouped => Columns.Any(c => c.Method != Queries.QueryColumnMethod.Group);

    /// <summary>The distinct tables it reads: reading the query requires reading each of them.</summary>
    public IEnumerable<TableMetadata> Sources => DataItems.Select(d => d.Table).Distinct();

    /// <summary>The column for a row field, or null if the field is not a column (a filter field).</summary>
    public QueryColumnMetadata? Column(FieldMetadata field) => Columns.FirstOrDefault(c => c.Field == field);
}

/// <summary>A data item: its table, which item it hangs from and how, the join pairs (own field, parent field) and its fixed filters.</summary>
public sealed record QueryDataItemMetadata(int Index, TableMetadata Table, int? Parent, Queries.QueryJoin Join,
    IReadOnlyList<(FieldMetadata Field, FieldMetadata ParentField)> Links, IReadOnlyList<QueryFieldFilter> Filters)
{
    /// <summary>
    /// Whether its rows may be missing: a <c>Left</c> join or hanging from an item that may be missing (its columns are nullable).
    /// </summary>
    public bool Optional { get; init; }
}

/// <summary>A filter in filter syntax on a field.</summary>
public sealed record QueryFieldFilter(FieldMetadata Field, string Filter);

/// <summary>A column: the row field, what it computes, from which data item and field, and the date part.</summary>
public sealed record QueryColumnMetadata(FieldMetadata Field, Queries.QueryColumnMethod Method, int? DataItem, FieldMetadata? Source, Queries.DatePart? Part);

/// <summary>A row filter field (with no value of its own) and the data item field it filters before grouping.</summary>
public sealed record QueryFilterFieldMetadata(FieldMetadata Field, int DataItem, FieldMetadata Source);
