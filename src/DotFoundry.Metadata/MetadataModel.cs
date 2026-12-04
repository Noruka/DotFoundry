using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Extensions;
using DotFoundry.Globalization;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>
/// Todo lo que el runtime, la base de datos y la UI saben de las tablas y páginas instaladas. Es inmutable: al instalar
/// una extensión se compila uno nuevo y se intercambia la referencia.
/// </summary>
public sealed class MetadataModel
{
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
    }

    private readonly Dictionary<Type, TableMetadata> _tablesByType;
    private readonly Dictionary<string, PageMetadata> _pagesByName;
    private readonly Dictionary<string, WidgetMetadata> _widgetsByName;
    private readonly Dictionary<string, RoleCenterMetadata> _roleCentersByName;
    private readonly Dictionary<string, ReportMetadata> _reportsByName;
    private IReadOnlyDictionary<Type, EnumMetadata> _enums = new Dictionary<Type, EnumMetadata>();

    /// <summary>Los enumerados de las tablas y los extensibles de las extensiones instaladas, con sus valores en este entorno.</summary>
    public IReadOnlyCollection<EnumMetadata> Enums => (IReadOnlyCollection<EnumMetadata>)_enums.Values;

    internal void SetEnums(IReadOnlyDictionary<Type, EnumMetadata> enums) => _enums = enums;

    /// <summary>Los valores de un tipo enumerado en este entorno (con los que añaden sus extensiones); uno sin compilar, los de su tipo.</summary>
    public EnumMetadata Enum(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return _enums.TryGetValue(type, out var found) ? found : EnumMetadata.Of(type);
    }

    /// <summary>Los informes de las extensiones instaladas (13/11/2026).</summary>
    public IReadOnlyList<ReportMetadata> Reports { get; }

    /// <summary>Informe por su nombre (<see cref="Reports.ReportAttribute.Name"/>).</summary>
    public ReportMetadata? FindReport(string name) => _reportsByName.GetValueOrDefault(name);

    /// <summary>Informe por su clase.</summary>
    public ReportMetadata? FindReport(Type reportType) => Reports.FirstOrDefault(r => r.ClrType == reportType);

    public IReadOnlyList<ExtensionMetadata> Extensions { get; }
    public IReadOnlyList<TableMetadata> Tables { get; }
    public IReadOnlyList<PageMetadata> Pages { get; }

    /// <summary>Catálogo de widgets de inicio: los declarados por todas las extensiones instaladas.</summary>
    public IReadOnlyList<WidgetMetadata> Widgets { get; }

    /// <summary>Role Centers (páginas de inicio) declarados por las extensiones instaladas.</summary>
    public IReadOnlyList<RoleCenterMetadata> RoleCenters { get; }

    /// <summary>Huella de las extensiones y versiones que forman el modelo; EF Core cachea un modelo por huella.</summary>
    public string Fingerprint { get; }

    /// <summary>Suscriptores de eventos de tabla y de integración de todas las extensiones, en orden de dependencias y declaración.</summary>
    public IReadOnlyList<SubscriberMetadata> Subscribers { get; }

    /// <summary>Pasos de instalación y actualización (una por extensión como mucho), en orden de dependencias.</summary>
    public IReadOnlyList<LifecycleMetadata> Lifecycles { get; }

    /// <summary>Jobs declarados por las extensiones.</summary>
    public IReadOnlyList<JobMetadata> Jobs { get; }

    /// <summary>Conjuntos de permisos declarados en código.</summary>
    public IReadOnlyList<PermissionSetMetadata> PermissionSets { get; }

    /// <summary>Clases <c>IExtensionStartup</c> que registran servicios, en orden de dependencias.</summary>
    public IReadOnlyList<StartupMetadata> Startups { get; }

    /// <summary>Tablas declaradas con <c>[Obsoleted(Removed)]</c>: el sincronizador las borra de la base de datos.</summary>
    public IReadOnlyList<(string Schema, string Name)> RemovedTables { get; }

    /// <summary>Suscriptores de un evento de tabla, para la tabla dada (también los suscritos a <see cref="TableEntity"/>, cualquier tabla).</summary>
    public IEnumerable<SubscriberMetadata> SubscribersOf(Type entityType, Events.TableEvent tableEvent)
        => Subscribers.Where(s => s.Event == tableEvent && s.TableType is not null && s.TableType.IsAssignableFrom(entityType));

    /// <summary>Suscriptores de un evento de integración.</summary>
    public IEnumerable<SubscriberMetadata> SubscribersOf(Type pageType, string actionName, Events.ActionEvent actionEvent)
        => Subscribers.Where(s => s.ActionEvent == actionEvent && s.PageType == pageType && s.ActionName == actionName);

    public IEnumerable<SubscriberMetadata> SubscribersOf(Type eventType)
        => Subscribers.Where(s => s.EventType is not null && s.EventType.IsAssignableFrom(eventType));

    public JobMetadata? FindJob(Type jobType) => Jobs.FirstOrDefault(j => j.ClrType == jobType);

    public TableMetadata Table(Type entityType) => _tablesByType.TryGetValue(entityType, out var table)
        ? table
        : throw new KeyNotFoundException($"{entityType.FullName} is not a table of the model.");

    public TableMetadata? FindTable(Type entityType) => _tablesByType.GetValueOrDefault(entityType);

    /// <summary>Página por su nombre completo de tipo.</summary>
    public PageMetadata? FindPage(string name) => _pagesByName.GetValueOrDefault(name);

    /// <summary>
    /// La lista que abre el drill-down de un campo calculado sobre <paramref name="table"/> (03/12/2026): la de
    /// <c>[Table(DrillDownPage = …)]</c> o, sin ella, la primera lista de la tabla. Null si no tiene ninguna.
    /// </summary>
    public PageMetadata? DrillDownPageFor(TableMetadata table)
        => DeclaredList(table, table.ClrType.GetCustomAttribute<DotFoundry.Tables.TableAttribute>()?.DrillDownPage) ?? FirstList(table);

    /// <summary>
    /// La lista del diálogo «Select from full list» de una relación con <paramref name="table"/> (03/12/2026): la de
    /// <c>[Table(LookupPage = …)]</c>, la de <c>DrillDownPage</c> o la primera lista de la tabla. Null si no tiene ninguna.
    /// </summary>
    public PageMetadata? LookupPageFor(TableMetadata table)
        => DeclaredList(table, table.ClrType.GetCustomAttribute<DotFoundry.Tables.TableAttribute>()?.LookupPage) ?? DrillDownPageFor(table);

    private PageMetadata? DeclaredList(TableMetadata table, Type? page)
        => page is null ? null : Pages.FirstOrDefault(p => p.ClrType == page && p.Kind == PageKind.List && p.Table == table);

    private PageMetadata? FirstList(TableMetadata table) => Pages.FirstOrDefault(p => p.Kind == PageKind.List && p.Table == table);

    /// <summary>Widget por su nombre completo de tipo.</summary>
    public WidgetMetadata? FindWidget(string name) => _widgetsByName.GetValueOrDefault(name);

    /// <summary>Role Center por su nombre completo de tipo.</summary>
    public RoleCenterMetadata? FindRoleCenter(string name) => _roleCentersByName.GetValueOrDefault(name);

    public static MetadataModel Empty { get; } = new([], [], [], "empty");
}

/// <summary>Lo que la fase 3 añade al modelo, agrupado para no alargar el constructor.</summary>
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
/// Un suscriptor de eventos ya validado: el método, la clase que lo declara (se crea por inyección si el método no es
/// estático), el evento (de tabla, con su tabla y opcionalmente su campo; o de integración, con el tipo del evento) y cómo
/// se rellena cada parámetro.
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
    Events.ActionEvent? ActionEvent = null);

/// <summary>Qué recibe cada parámetro de un suscriptor.</summary>
public enum SubscriberParameter
{
    /// <summary>La fila del evento de tabla.</summary>
    Record,
    /// <summary>El objeto del evento de integración.</summary>
    Event,
    /// <summary>El nombre del campo validado (<c>OnAfterValidate</c>).</summary>
    FieldName,
    Data,
    User,
    CancellationToken,
    /// <summary>Un servicio, resuelto por inyección de dependencias.</summary>
    Service,
    /// <summary>La selección de la acción suscrita (<c>IQueryable&lt;T&gt;</c>).</summary>
    Selection,
    /// <summary>El <c>ActionContext</c> de la acción suscrita.</summary>
    ActionContext,
}

/// <summary>El paso de instalación y actualización de una extensión.</summary>
public sealed record LifecycleMetadata(Type ClrType, ExtensionMetadata Extension);

/// <summary>Un job declarado por una extensión; <see cref="Id"/> es único en la plataforma (<c>extensión:nombre</c>).</summary>
public sealed record JobMetadata(Type ClrType, string Name, string Caption, string? Cron, bool PerCompany, ExtensionMetadata Extension, int TimeoutMinutes = 60)
{
    private readonly string _caption = Caption;

    /// <summary>El caption en el idioma del usuario (<see cref="Translations"/>); <see cref="SourceCaption"/> es el del código.</summary>
    public string Caption { get => Translations.Of(ClrType.Assembly, _caption); init => _caption = value; }

    /// <summary>El caption del código, en inglés: la clave de las traducciones y de las direcciones.</summary>
    public string SourceCaption => _caption;

    public string Id => $"{Extension.Id}:{Name}";

    /// <summary>Los parámetros que declara con <c>[JobParameter]</c> (03/12/2026).</summary>
    public IReadOnlyList<JobParameterMetadata> Parameters { get; init; } = [];

    /// <summary>Valores iniciales de las entradas nuevas de la cola: intentos, espera entre ellos y categoría.</summary>
    public int MaxAttempts { get; init; } = 1;

    public int RerunDelaySeconds { get; init; } = 60;

    public string? Category { get; init; }
}

/// <summary>Un parámetro de un job (<c>[JobParameter]</c>).</summary>
public sealed record JobParameterMetadata(string Name, bool Required, string? Description);

/// <summary>Un conjunto de permisos declarado en código, ya resuelto contra las tablas y páginas del modelo.</summary>
public sealed record PermissionSetMetadata(
    Type ClrType,
    string Code,
    string Name,
    ExtensionMetadata Extension,
    IReadOnlyList<(TableMetadata Table, Security.TablePermission Permission)> Tables,
    IReadOnlyList<PageMetadata> Pages)
{
    /// <summary>Los informes que deja ejecutar (13/11/2026).</summary>
    public IReadOnlyList<ReportMetadata> Reports { get; init; } = [];

    /// <summary>Los permisos indirectos por tabla (03/12/2026).</summary>
    public IReadOnlyList<(TableMetadata Table, Security.TablePermission Permission)> Indirect { get; init; } = [];
}

/// <summary>Una clase que registra servicios de su extensión.</summary>
public sealed record StartupMetadata(Type ClrType, ExtensionMetadata Extension);

public sealed record ExtensionMetadata(string Id, string Name, string Schema, Version Version, Assembly Assembly, IReadOnlyList<ExtensionDependency> Dependencies)
{
    /// <summary>El producto con el que se vende (<see cref="ExtensionAttribute.LicenseProduct"/>); null, libre.</summary>
    public string? LicenseProduct { get; init; }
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

    /// <summary>En una tabla compañera (<see cref="ExtendsTableAttribute"/>), la tabla que extiende; null en una tabla normal.</summary>
    public TableMetadata? Extends { get; }

    /// <summary>Si esta tabla es la compañera de otra (sus campos se muestran como parte de aquella).</summary>
    public bool IsExtension => Extends is not null;

    /// <summary>Las tablas compañeras que añaden campos a esta, en orden de dependencias.</summary>
    public IReadOnlyList<TableMetadata> Extensions => _extensions;

    /// <summary>Nombres físicos de los campos declarados con <c>[Obsoleted(Removed)]</c>: el sincronizador borra sus columnas.</summary>
    public IReadOnlyList<string> RemovedFields { get; }

    private void AddExtension(TableMetadata extension)
    {
        _extensions.Add(extension);
        foreach (var field in extension.Fields.Where(f => !f.IsSystem))
            _fieldsByKey[field.Key] = field;
    }

    private readonly Dictionary<string, FieldMetadata> _fieldsByKey = new(StringComparer.Ordinal);

    /// <summary>Los campos propios más los que añaden sus extensiones de tabla (sin los de sistema de estas), en ese orden.</summary>
    public IEnumerable<FieldMetadata> AllFields => Fields.Concat(_extensions.SelectMany(e => e.Fields.Where(f => !f.IsSystem)));

    /// <summary>Campos calculados en la consulta (FlowFields y computed <c>Sql</c>) propios y de las extensiones.</summary>
    public IEnumerable<FieldMetadata> AllFlowFields => AllFields.Where(f => f.IsSqlCalculated);

    /// <summary>Un campo por su clave (<see cref="FieldMetadata.Key"/>): propio o de una extensión de tabla; null si no existe.</summary>
    public FieldMetadata? FindField(string key)
        => _fieldsByProperty.TryGetValue(key, out var own) ? own : _fieldsByKey.GetValueOrDefault(key);

    /// <summary>El campo al que corresponde una propiedad de la tabla o de una de sus extensiones, o null.</summary>
    public FieldMetadata? FindField(PropertyInfo property)
    {
        if (property.DeclaringType!.IsAssignableFrom(ClrType))
            return _fieldsByProperty.GetValueOrDefault(property.Name);
        return _extensions.FirstOrDefault(e => property.DeclaringType.IsAssignableFrom(e.ClrType))?.Fields.FirstOrDefault(f => f.Property.Name == property.Name);
    }

    /// <summary>Campos <see cref="MediaAttribute"/> propios y de las extensiones: la limpieza del almacenamiento mira qué archivos referencian.</summary>
    public IEnumerable<FieldMetadata> MediaFields => AllFields.Where(f => f.IsMedia);

    /// <summary>Identificador de la tabla en los permisos y en los archivos: <c>esquema.tabla</c>.</summary>
    public string QualifiedName => $"{Schema}.{Name}";

    /// <summary>
    /// Campos con una relación simple (<see cref="TableRelationAttribute"/> sin <c>When</c>): cada uno es una clave foránea en
    /// PostgreSQL. Los de relaciones condicionales están en <see cref="FieldMetadata.Relations"/>.
    /// </summary>
    public IEnumerable<FieldMetadata> Relations => Fields.Where(f => f.Relation is not null);

    /// <summary>Campos cuyas relaciones comprueba el framework al guardar: las condicionales y las que llevan <c>Filter</c>.</summary>
    public IReadOnlyList<FieldMetadata> CheckedRelations { get; internal set; } = [];

    /// <summary>
    /// Las relaciones condicionales de otras tablas que apuntan a esta (03/12/2026): sin clave foránea, el framework impide
    /// borrar una fila referenciada y arrastra la clave nueva al renombrarla.
    /// </summary>
    public IReadOnlyList<RelationReference> ConditionalReferences { get; internal set; } = [];

    /// <summary>
    /// Si se puede cambiar la clave de una fila guardada (<see cref="TableAttribute.AllowRename"/>; nunca en una tabla virtual,
    /// de configuración, con clave autoincremental o sin clave propia).
    /// </summary>
    public bool AllowRename { get; internal init; }

    /// <summary>
    /// Campos calculados en la consulta: los <see cref="FlowFieldAttribute"/> y los computed <c>Sql</c>
    /// (<see cref="ComputedAttribute"/>); no están en la base de datos, se calculan en la misma consulta que la fila.
    /// </summary>
    public IEnumerable<FieldMetadata> FlowFields => Fields.Where(f => f.IsSqlCalculated);

    /// <summary>
    /// Campos computed que se calculan en memoria después de leer las filas (<c>Value</c>, <c>ValueAsync</c>, <c>Batch</c>),
    /// en el orden en que la tabla los define.
    /// </summary>
    public IReadOnlyList<FieldMetadata> MemoryComputedFields { get; internal set; } = [];

    /// <summary>Campos que existen como columna (todos menos los calculados y los FlowFilter).</summary>
    public IEnumerable<FieldMetadata> StoredFields => Fields.Where(f => f.IsStored);

    /// <summary>Campos FlowFilter propios y de las extensiones: el «Filter totals by» del panel de filtros.</summary>
    public IEnumerable<FieldMetadata> FlowFilterFields => AllFields.Where(f => f.IsFlowFilter);

    public bool HasFlowFields => Fields.Any(f => f.IsSqlCalculated);

    private readonly Dictionary<string, FieldMetadata> _fieldsByProperty;

    public Type ClrType { get; }

    /// <summary>Nombre físico de la tabla en PostgreSQL; hoy también su identificador estable.</summary>
    public string Name { get; }
    public string Schema => Extension.Schema;
    public ExtensionMetadata Extension { get; }
    /// <summary>El caption en el idioma del usuario (<see cref="Translations"/>); <see cref="SourceCaption"/> es el del código.</summary>
    public string Caption => Translations.Of(ClrType.Assembly, SourceCaption);

    /// <summary>El caption del código, en inglés: la clave de las traducciones.</summary>
    public string SourceCaption { get; }
    public IReadOnlyList<FieldMetadata> Fields { get; }
    public IReadOnlyList<FieldMetadata> PrimaryKey { get; }
    public ObsoleteState? Obsolete { get; }

    /// <summary>
    /// La tabla lleva la columna de sistema <c>company_name</c>
    /// (<see cref="CompanyField"/>), cada empresa ve solo sus filas y las filas nuevas se asignan a la empresa actual.
    /// </summary>
    public bool DataPerCompany { get; }

    /// <summary>El campo de sistema <c>company_name</c>, solo en las tablas por empresa.</summary>
    public FieldMetadata? CompanyField => DataPerCompany ? _fieldsByProperty.GetValueOrDefault(nameof(TableEntity.CompanyName)) : null;

    /// <summary>La clave primaria sin la empresa: los campos que el desarrollador declaró con <c>[Key]</c> (o SystemId).</summary>
    public IEnumerable<FieldMetadata> BusinessKey => PrimaryKey.Where(f => f != CompanyField);

    /// <summary>
    /// Los campos de la clave que hay que rellenar antes de insertar una fila: los de <see cref="BusinessKey"/> salvo
    /// SystemId (lo pone el framework) y el autoincremental (lo pone PostgreSQL).
    /// </summary>
    public IEnumerable<FieldMetadata> KeyToFill => BusinessKey.Where(f => !f.IsSystem && !f.AutoIncrement && f.NumberSeries is null && !(IsSetup && f.Property.Name == nameof(SetupTable.PrimaryKey)));

    /// <summary>
    /// Tabla sin tabla de PostgreSQL (<see cref="TableType.Virtual"/>): sus filas las da un <see cref="TableSource{TEntity}"/>
    /// y el servicio de tablas las filtra, ordena y pagina en memoria. No entra en el modelo de EF Core ni en el sincronizador.
    /// </summary>
    public bool IsVirtual { get; internal init; }

    /// <summary>
    /// La consulta declarativa de la que es fila (<c>QueryDefinition&lt;TRow&gt;</c>, 03/12/2026), o null en una tabla. Una
    /// consulta no tiene tabla en PostgreSQL ni entra en el modelo de EF Core: sus filas las construye la capa de datos con
    /// una sola consulta SQL sobre sus tablas origen, y es de solo lectura.
    /// </summary>
    public QueryMetadata? Query { get; internal set; }

    /// <summary>Si es la fila de una consulta (<see cref="Query"/>).</summary>
    public bool IsQuery => Query is not null;

    /// <summary>Si tiene tabla en PostgreSQL: ni virtual ni consulta.</summary>
    public bool IsStored => !IsVirtual && !IsQuery;

    /// <summary>
    /// Si «Copy company» copia sus filas (<see cref="TableAttribute.CopyWithCompany"/>, por defecto sí). Solo cuenta en una
    /// tabla por empresa; una extensión de tabla sigue a la tabla que extiende.
    /// </summary>
    public bool CopyWithCompany { get; internal init; } = true;

    /// <summary>Si la tabla lleva <see cref="NoChangeLogAttribute"/>.</summary>
    public bool NoChangeLog { get; internal init; }

    /// <summary>
    /// Si los cambios de sus filas van al registro de cambios (20/11/2026): toda tabla de PostgreSQL sin <c>[NoChangeLog]</c>.
    /// Una extensión de tabla sigue a la tabla que extiende (sus campos se registran como de aquella).
    /// </summary>
    public bool IsChangeLogged => IsStored && !NoChangeLog && (Extends?.IsChangeLogged ?? true);

    /// <summary>Las claves secundarias declaradas (<see cref="IndexAttribute"/>, <see cref="UniqueAttribute"/>), sin la empresa.</summary>
    public IReadOnlyList<IndexMetadata> Indexes { get; internal init; } = [];

    /// <summary>Tabla de configuración de una sola fila (<see cref="SetupTable"/>): su clave es siempre el texto vacío.</summary>
    public bool IsSetup => typeof(SetupTable).IsAssignableFrom(ClrType);

    /// <summary>¿Tiene valor cada campo de <see cref="KeyToFill"/>? Una fila nueva no se inserta antes (texto vacío cuenta como sin valor).</summary>
    public bool IsKeyComplete(TableEntity entity) => KeyToFill.All(k => k.GetValue(entity) is { } value && value is not "");

    /// <summary>Un campo por su clave: el nombre de la propiedad, o <c>Extensión.Propiedad</c> si lo añade una extensión de tabla.</summary>
    public FieldMetadata Field(string key) => FindField(key)
        ?? throw new KeyNotFoundException($"{ClrType.Name} has no field '{key}'.");

    /// <summary>El campo de una propiedad de la tabla o de una de sus extensiones (lo que declara una página).</summary>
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

    /// <summary>El caption en el idioma del usuario (<see cref="Translations"/>); <see cref="SourceCaption"/> es el del código.</summary>
    public string Caption { get => Translations.Of(Property.DeclaringType?.Assembly, _caption); init => _caption = value; }

    /// <summary>El caption del código, en inglés: la clave de las traducciones y de las direcciones.</summary>
    public string SourceCaption => _caption;

    /// <summary>
    /// La relación simple con otra tabla (una sola, sin <c>When</c>), o null. La rellena el compilador cuando ya existen todas
    /// las tablas. Un campo con relaciones condicionales la tiene a null: su relación depende de la fila (<c>RelationChecks.RelationFor</c>).
    /// </summary>
    public TableRelationMetadata? Relation { get; internal set; }

    /// <summary>
    /// Todas las relaciones del campo en el orden en que se evalúan (la de «si no», al final); una sola si es simple, ninguna
    /// si no tiene (03/12/2026).
    /// </summary>
    public IReadOnlyList<TableRelationMetadata> Relations { get; internal set; } = [];

    /// <summary>
    /// Si el campo tiene relaciones condicionales (<c>When</c>): sin clave foránea, la relación depende de la fila
    /// (<c>RelationChecks.RelationFor</c> en la capa de datos).
    /// </summary>
    public bool HasConditionalRelations => Relations.Count > 0 && Relation is null;

    private EnumMetadata? _enum;

    /// <summary>
    /// Los valores del campo si es un enumerado (un <c>enum</c> de C# o un <see cref="ExtensibleEnum{T}"/>), con los que añaden
    /// las extensiones instaladas en el entorno; null si no lo es. Lo fija el compilador.
    /// </summary>
    public EnumMetadata? Enum
    {
        get => _enum ??= EnumMetadata.IsEnum(ClrType) ? EnumMetadata.Of(ClrType) : null;
        internal set => _enum = value;
    }

    /// <summary>Cómo se calcula si es un campo calculado, o null si es una columna.</summary>
    public FlowFieldMetadata? Flow { get; internal set; }

    /// <summary>La serie numérica que da valor al campo al insertar (<see cref="NumberSeriesAttribute"/>), o null.</summary>
    public NumberSeriesMetadata? NumberSeries { get; internal set; }

    /// <summary>Cómo se calcula si es un campo computed (<see cref="ComputedAttribute"/>); la fija el compilador.</summary>
    public ComputedMetadata? Computed { get; internal set; }

    /// <summary>Si el campo lleva <see cref="ComputedAttribute"/>.</summary>
    public bool IsComputed { get; init; }

    /// <summary>Un campo calculado (FlowField o computed) no se edita ni se guarda.</summary>
    public bool IsCalculated => Flow is not null || IsComputed;

    /// <summary>
    /// Las tablas que hay que leer para calcular el campo: la origen de un FlowField y, en un computed <c>Sql</c>, las de los
    /// FlowFields que usa. Quien no puede leerlas no ve el valor (se queda sin calcular).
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

    /// <summary>Calculado en la consulta (FlowField o computed <c>Sql</c>): se proyecta con la fila y se ordena y filtra por él.</summary>
    public bool IsSqlCalculated => Flow is not null || Computed?.Kind == ComputedKind.Sql;

    /// <summary>
    /// Su valor solo existe en memoria, después de leer la fila: una variable de página o un computed que no es <c>Sql</c>.
    /// No se ordena ni se filtra por él.
    /// </summary>
    public bool IsInMemory => IsVariable || IsComputed && Computed?.Kind != ComputedKind.Sql;

    /// <summary>Campo FlowFilter (<see cref="FlowFilterFieldAttribute"/>): un filtro para los campos calculados, sin columna ni valor propio.</summary>
    public bool IsFlowFilter { get; init; }

    /// <summary>Si el campo es una columna de la tabla (ni calculado, ni FlowFilter, ni variable de página).</summary>
    public bool IsStored => Flow is null && !IsComputed && !IsFlowFilter && !IsVariable;

    /// <summary>
    /// Variable de una página (<see cref="Pages.PageVariableAttribute"/>): no es de la tabla; su valor por fila lo calcula la
    /// página al cargar (<see cref="Pages.IAfterGetRecord{TEntity}"/>) y se guarda junto a la fila (<see cref="TableEntity.PageVariable"/>).
    /// </summary>
    public bool IsVariable { get; init; }

    /// <summary>
    /// Campo autoincremental (<see cref="AutoIncrementAttribute"/>): siempre de la clave y de tipo <c>int</c>; PostgreSQL le
    /// da valor al insertar, así que no se edita y no hace falta para considerar completa la clave de una fila nueva.
    /// </summary>
    public bool AutoIncrement { get; init; }

    /// <summary>
    /// Campo <see cref="MediaAttribute"/>: un <c>Guid?</c> con el identificador de un archivo del almacenamiento del entorno
    /// (<c>dotfoundry.stored_file</c>); la UI lo sube, lo previsualiza y lo enlaza para descargarlo.
    /// </summary>
    public bool IsMedia { get; init; }

    /// <summary>
    /// Si la lupa de una lista puede buscar en el campo (03/12/2026): guardado y de texto, número, fecha, sí/no o enumerado.
    /// Los calculados, <c>[Media]</c>, JSON, variables y FlowFilter no (una subconsulta por fila y columna sería cara, o no
    /// hay valor que comparar).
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

    /// <summary>Si el campo lleva <see cref="NoChangeLogAttribute"/>: sus cambios no van al registro de cambios.</summary>
    public bool NoChangeLog { get; init; }

    /// <summary>
    /// Si los cambios del campo van al registro de cambios (20/11/2026): una columna que no es de sistema ni lleva
    /// <c>[NoChangeLog]</c>, en una tabla que se registra (<see cref="TableMetadata.IsChangeLogged"/>).
    /// </summary>
    public bool IsChangeLogged => IsStored && !IsSystem && !NoChangeLog;

    /// <summary>
    /// Un campo <c>jsonb</c> (de tipo <see cref="System.Text.Json.JsonDocument"/>): un documento JSON con la forma que quiera la
    /// extensión. Se filtra y ordena por una ruta de claves, <c>Campo/clave/subclave</c> (<c>TableQuery.JsonPath</c> en DotFoundry.Data).
    /// </summary>
    public bool IsJson => (Nullable.GetUnderlyingType(ClrType) ?? ClrType) == typeof(System.Text.Json.JsonDocument);

    /// <summary>Guarda el código de un usuario de la plataforma (<see cref="UserCodeAttribute"/>).</summary>
    public bool IsUserCode { get; init; }

    /// <summary>El texto no puede quedar vacío (<see cref="NotBlankAttribute"/>). Lo comprueba <see cref="FieldRules"/>.</summary>
    public bool NotBlank { get; init; }

    /// <summary><c>[Secret]</c>: cifrado en la base de datos, fuera de la API, de Excel y del registro de cambios (03/12/2026).</summary>
    public bool IsSecret { get; init; }

    /// <summary>Valor mínimo (<see cref="MinValueAttribute"/>) ya convertido al tipo del campo, o null.</summary>
    public IComparable? MinValue { get; init; }

    /// <summary>Valor máximo (<see cref="MaxValueAttribute"/>) ya convertido al tipo del campo, o null.</summary>
    public IComparable? MaxValue { get; init; }

    /// <summary>Decimales mínimos al mostrar y máximos al guardar (<see cref="DecimalPlacesAttribute"/>), o null.</summary>
    public FieldDecimals? DecimalPlaces { get; init; }

    /// <summary>La UI muestra vacío el 0 (<see cref="BlankZeroAttribute"/>).</summary>
    public bool BlankZero { get; init; }

    /// <summary>La tabla que declara el campo: la propia, o la compañera si lo añade una extensión de tabla. La fija el modelo.</summary>
    public TableMetadata Owner { get; internal set; } = null!;

    /// <summary>Si el campo lo añade una extensión de tabla (vive en la tabla compañera).</summary>
    public bool IsExtensionField => Owner.IsExtension;

    /// <summary>
    /// Identificador del campo en filtros, orden y columnas de la UI: el nombre de la propiedad, o <c>Extensión.Propiedad</c>
    /// cuando lo añade una extensión de tabla (dos extensiones pueden repetir un nombre de propiedad).
    /// </summary>
    public string Key => IsExtensionField ? $"{Owner.ClrType.Name}.{Property.Name}" : Property.Name;

    /// <summary>El valor del campo en la fila: de la propia fila, o de su fila de extensión si es un campo añadido.</summary>
    public object? GetValue(TableEntity entity) => IsVariable
        ? entity.PageVariable(Property.Name) ?? (ClrType.IsValueType && Nullable.GetUnderlyingType(ClrType) is null ? Activator.CreateInstance(ClrType) : null)
        : Property.GetValue(IsExtensionField ? entity.Extension(Owner.ClrType) : entity);

    public void SetValue(TableEntity entity, object? value)
    {
        if (IsVariable) entity.SetPageVariable(Property.Name, value);
        else Property.SetValue(IsExtensionField ? entity.Extension(Owner.ClrType) : entity, value);
    }
}

/// <summary>
/// Una clave secundaria (<see cref="IndexAttribute"/>): su nombre en PostgreSQL y sus campos en orden. En una tabla por
/// empresa el índice real empieza por <c>company_name</c>; un único ignora las filas con un campo de texto vacío o nulo.
/// </summary>
/// <summary>Los decimales de un campo (<see cref="DecimalPlacesAttribute"/>): al menos <c>Min</c> al mostrar, redondeo a <c>Max</c> al guardar.</summary>
public sealed record FieldDecimals(int Min, int Max)
{
    /// <summary>El formato .NET con esos decimales: <c>#,##0.00###</c> para 2:5.</summary>
    public string Format => Max == 0 ? "#,##0" : "#,##0." + new string('0', Min) + new string('#', Max - Min);

    /// <summary>El mismo formato sin separador de miles, para un control donde se escribe: <c>0.00###</c>.</summary>
    public string InputFormat => Format[4..];
}

public sealed record IndexMetadata(string Name, IReadOnlyList<FieldMetadata> Fields, bool Unique);

/// <summary>De dónde sale la serie de un campo numerado: el campo de texto de la tabla de configuración que guarda su código.</summary>
public sealed record NumberSeriesMetadata(TableMetadata Setup, FieldMetadata SetupField);

/// <summary>Relación de un campo con una tabla (<see cref="TableRelationAttribute"/>), ya resuelta contra el modelo.</summary>
public sealed record TableRelationMetadata(
    TableMetadata Table,
    FieldMetadata Field,
    FieldMetadata? DisplayField,
    RelationDelete OnDelete,
    string ConstraintName)
{
    /// <summary>Cuándo vale (<see cref="TableRelationAttribute.When"/>): condiciones sobre campos de la fila; vacío, siempre.</summary>
    public IReadOnlyList<RelationCondition> When { get; init; } = [];

    /// <summary>Qué filas de <see cref="Table"/> se pueden elegir (<see cref="TableRelationAttribute.Filter"/>); vacío, todas.</summary>
    public IReadOnlyList<RelationCondition> Filters { get; init; } = [];

    /// <summary>Si la relación es una de varias o lleva <c>When</c>: no tiene clave foránea y la comprueba el framework.</summary>
    public bool IsConditional { get; init; }

    /// <summary>Si es una clave foránea en PostgreSQL: una relación simple hacia una tabla que no es virtual.</summary>
    public bool HasForeignKey => !IsConditional && Table.IsStored;
}

/// <summary>
/// Una condición de una relación (03/12/2026): el campo <see cref="Field"/> cumple el filtro <see cref="Filter"/> (sintaxis de
/// filtros) o, en un <c>Filter</c>, es igual al campo <see cref="From"/> de la fila que se edita (<c>FIELD(Prop)</c>).
/// </summary>
public sealed record RelationCondition(FieldMetadata Field, string? Filter, FieldMetadata? From)
{
    public override string ToString() => From is null ? $"{Field.Property.Name}={Filter}" : $"{Field.Property.Name}=FIELD({From.Property.Name})";
}

/// <summary>Un campo de <see cref="Source"/> con una relación condicional hacia la tabla que lo guarda.</summary>
public sealed record RelationReference(TableMetadata Source, FieldMetadata Field, TableRelationMetadata Relation);

/// <summary>
/// Cómo se calcula un campo computed (03/12/2026): la expresión <see cref="Sql"/>, que la consulta traduce, o el código que corre
/// en memoria (<see cref="Value"/>, <see cref="ValueAsync"/>, <see cref="Batch"/>). <see cref="Dependencies"/> son los campos que
/// usa la expresión <c>Sql</c> (para los permisos y los ciclos); en memoria no se conocen.
/// </summary>
public sealed class ComputedMetadata
{
    public required ComputedKind Kind { get; init; }
    public LambdaExpression? Sql { get; init; }
    public Func<TableEntity, object?>? Value { get; init; }
    public Func<TableEntity, DotFoundry.Pages.RecordContext, Task<object?>>? ValueAsync { get; init; }
    public Func<IReadOnlyList<TableEntity>, DotFoundry.Pages.RecordContext, Task<IReadOnlyDictionary<TableEntity, object?>>>? Batch { get; init; }

    /// <summary>Posición en la definición de la tabla: los de memoria se calculan en ese orden.</summary>
    public int Order { get; init; }

    public IReadOnlyList<FieldMetadata> Dependencies { get; internal set; } = [];
}

/// <summary>Cálculo de un campo calculado (<see cref="FlowFieldAttribute"/>), ya resuelto contra el modelo.</summary>
public sealed record FlowFieldMetadata(
    FlowMethod Method,
    TableMetadata Source,
    FieldMetadata? SourceField,
    IReadOnlyList<FlowFilterMetadata> Filters);

/// <summary>
/// Una condición de un campo calculado: <c>SourceField == Field</c> de esta tabla, <c>SourceField == Constant</c>, o
/// <c>SourceField</c> cumple <see cref="Filter"/> (sintaxis de filtros). Con un <see cref="Field"/> FlowFilter, el filtro es el
/// valor que tenga ese campo en la consulta (<c>FlowScope</c>).
/// </summary>
public sealed record FlowFilterMetadata(FieldMetadata SourceField, FieldMetadata? Field, object? Constant, string? Filter = null);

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

    /// <summary>El caption en el idioma del usuario (<see cref="Translations"/>); <see cref="SourceCaption"/> es el del código.</summary>
    public string Caption { get => Translations.Of(ClrType.Assembly, _caption); init => _caption = value; }

    /// <summary>El caption del código, en inglés: la clave de las traducciones y de las direcciones.</summary>
    public string SourceCaption => _caption;

    /// <summary>Aparece en el buscador (Ctrl+K) solo si tiene categoría de uso.</summary>
    public bool Searchable => Category != UsageCategory.None;

    /// <summary>
    /// Inserción diferida (<see cref="PageAttribute.DelayedInsert"/>): en una lista, «New» añade una línea en el grid; en una
    /// ficha, el registro nuevo se inserta al salir de él y no al completar la clave.
    /// </summary>
    public bool DelayedInsert { get; init; }

    /// <summary>Si usuarios y perfiles pueden personalizar la página (<see cref="PageAttribute.Personalizable"/>, por defecto sí).</summary>
    public bool Personalizable { get; init; } = true;

    /// <summary>Si la lista ofrece «Export to Excel» (<see cref="PageAttribute.ExcelExport"/>): solo listas y subpáginas de lista internas.</summary>
    public bool ExcelExport { get; init; }

    /// <summary>Si la lista ofrece «Import from Excel» (<see cref="PageAttribute.ExcelImport"/>); además hace falta permiso de insertar o modificar.</summary>
    public bool ExcelImport { get; init; }

    /// <summary>Se sirve también sin sesión en <c>/{tenant}/{entorno}/public/{página}</c> (<see cref="PageAccess.Public"/>).</summary>
    public bool IsPublic { get; init; }

    /// <summary>Si la página se puede abrir incrustada con un enlace firmado (<see cref="PageAccess.Embedded"/>).</summary>
    public bool IsEmbeddable { get; init; }

    /// <summary>En una página API, lo que publica por OData (<see cref="ApiPageAttribute"/>); null en el resto.</summary>
    public ApiMetadata? Api { get; init; }

    /// <summary>Las variables de la página (<see cref="PageVariableAttribute"/>), como campos de solo lectura que no son de la tabla.</summary>
    public IReadOnlyList<FieldMetadata> Variables { get; init; } = [];

    /// <summary>Si la página calcula algo por fila al cargar (<see cref="IAfterGetRecord{TEntity}"/> o <see cref="IAfterGetRecords{TEntity}"/>).</summary>
    public bool HandlesRecords { get; init; }

    /// <summary>Las propiedades de estado de la página (<see cref="PageStateAttribute"/>), que se copian entre instancias.</summary>
    public IReadOnlyList<PropertyInfo> State { get; init; } = [];

    /// <summary>Si la página tiene <see cref="IOnOpenPage"/>.</summary>
    public bool OnOpenPage { get; init; }

    /// <summary>Si la página tiene <see cref="IOnNewRecord{TEntity}"/>.</summary>
    public bool OnNewRecord { get; init; }

    /// <summary>Si la página tiene <see cref="IOnQueryClosePage{TEntity}"/>.</summary>
    public bool OnQueryClosePage { get; init; }

    /// <summary>Lo que muestra una columna o un campo de la página: un campo de la tabla (o de una extensión) o una variable.</summary>
    public FieldMetadata? FindField(PropertyInfo property)
        => property.DeclaringType?.IsAssignableTo(typeof(PageDefinition)) == true
            ? Variables.FirstOrDefault(v => v.Property.Name == property.Name)
            : Table.FindField(property);

    public FieldMetadata Field(PropertyInfo property) => FindField(property)
        ?? throw new KeyNotFoundException($"{ClrType.Name} shows no field '{property.DeclaringType?.Name}.{property.Name}'.");

    /// <summary>Las reglas <c>Editable</c> de la página y de sus campos, para comprobarlas al guardar.</summary>
    public bool HasEditableRules => Layout.EditableWhen is not null
        || Layout.Columns.Concat(Layout.Groups.SelectMany(g => g.Fields)).Any(f => f.EditableWhen is not null);

    /// <summary>Las acciones de la página, en orden de declaración: las de la propia clase y después las añadidas con <see cref="ExtendsPageAttribute"/>.</summary>
    public IReadOnlyList<PageActionMetadata> Actions { get; init; } = [];

    /// <summary>Las clases con <c>[ExtendsPage]</c> que añaden algo a esta página (sus extensiones de página), en orden de compilación.</summary>
    public IReadOnlyList<Type> ExtendedBy { get; init; } = [];

    public PageActionMetadata? FindAction(string name) => Actions.FirstOrDefault(a => a.Name == name);

    /// <summary>Los informes colocados en la página con <see cref="Reports.PageReportAttribute"/>.</summary>
    public IReadOnlyList<PageReportMetadata> Reports { get; init; } = [];
}

/// <summary>Un widget del catálogo: su tipo, la tabla que lee (null en los de enlaces) y lo que declaró en <c>Build</c>.</summary>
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

    /// <summary>El caption en el idioma del usuario (<see cref="Translations"/>); <see cref="SourceCaption"/> es el del código.</summary>
    public string Caption { get => Translations.Of(ClrType.Assembly, _caption); init => _caption = value; }

    /// <summary>El caption del código, en inglés: la clave de las traducciones y de las direcciones.</summary>
    public string SourceCaption => _caption;
}

/// <summary>Un widget colocado en un Role Center, ya con posición y tamaño completos.</summary>
public sealed record RoleCenterWidget(WidgetMetadata Widget, int Column, int Row, int ColumnSpan, int RowSpan);

/// <summary>Un Role Center: su disposición por defecto y, si la declara, el perfil que lo abre.</summary>
public sealed record RoleCenterMetadata(
    Type ClrType,
    string Name,
    string Caption,
    ExtensionMetadata Extension,
    IReadOnlyList<RoleCenterWidget> Widgets,
    ProfileAttribute? Profile)
{
    private readonly string _caption = Caption;

    /// <summary>El caption en el idioma del usuario (<see cref="Translations"/>); <see cref="SourceCaption"/> es el del código.</summary>
    public string Caption { get => Translations.Of(ClrType.Assembly, _caption); init => _caption = value; }

    /// <summary>El caption del código, en inglés: la clave de las traducciones y de las direcciones.</summary>
    public string SourceCaption => _caption;
}

/// <summary>
/// Una consulta declarativa compilada (03/12/2026): sus elementos de datos en orden (el primero es el <c>From</c>), sus columnas
/// (los campos de la fila), los campos de filtro que se aplican antes de agrupar, los filtros sobre columnas (después) y el
/// orden con su límite.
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

    /// <summary>La clase <c>QueryDefinition&lt;TRow&gt;</c>.</summary>
    public Type Definition { get; }
    public IReadOnlyList<QueryDataItemMetadata> DataItems { get; }
    public IReadOnlyList<QueryColumnMetadata> Columns { get; }
    public IReadOnlyList<QueryFilterFieldMetadata> FilterFields { get; }
    public IReadOnlyList<QueryFieldFilter> Having { get; }
    public IReadOnlyList<(FieldMetadata Column, bool Descending)> Order { get; }
    public int? Top { get; }

    /// <summary>Si alguna columna es un total: entonces las columnas <c>Group</c> agrupan (<c>GROUP BY</c>).</summary>
    public bool IsGrouped => Columns.Any(c => c.Method != Queries.QueryColumnMethod.Group);

    /// <summary>Las tablas que lee, sin repetir: leer la consulta exige leer cada una.</summary>
    public IEnumerable<TableMetadata> Sources => DataItems.Select(d => d.Table).Distinct();

    /// <summary>La columna de un campo de la fila, o null si el campo no es columna (un campo de filtro).</summary>
    public QueryColumnMetadata? Column(FieldMetadata field) => Columns.FirstOrDefault(c => c.Field == field);
}

/// <summary>Un elemento de datos: su tabla, de cuál cuelga y cómo, los pares de la unión (campo propio, campo del padre) y sus filtros fijos.</summary>
public sealed record QueryDataItemMetadata(int Index, TableMetadata Table, int? Parent, Queries.QueryJoin Join,
    IReadOnlyList<(FieldMetadata Field, FieldMetadata ParentField)> Links, IReadOnlyList<QueryFieldFilter> Filters)
{
    /// <summary>
    /// Si sus filas pueden faltar: una unión <c>Left</c> o colgada de un elemento que puede faltar (sus columnas son anulables).
    /// </summary>
    public bool Optional { get; init; }
}

/// <summary>Un filtro con la sintaxis de filtros sobre un campo.</summary>
public sealed record QueryFieldFilter(FieldMetadata Field, string Filter);

/// <summary>Una columna: el campo de la fila, qué calcula, de qué elemento de datos y campo, y la parte de fecha.</summary>
public sealed record QueryColumnMetadata(FieldMetadata Field, Queries.QueryColumnMethod Method, int? DataItem, FieldMetadata? Source, Queries.DatePart? Part);

/// <summary>Un campo de filtro de la fila (sin valor propio) y el campo del elemento de datos que filtra antes de agrupar.</summary>
public sealed record QueryFilterFieldMetadata(FieldMetadata Field, int DataItem, FieldMetadata Source);
