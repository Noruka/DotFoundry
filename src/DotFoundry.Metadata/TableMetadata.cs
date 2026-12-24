using System.Reflection;
using DotFoundry.Globalization;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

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

/// <summary>
/// A secondary key (<see cref="IndexAttribute"/>): its PostgreSQL name and its fields in order. On a per-company table the
/// actual index starts with <c>company_name</c>; a unique index ignores rows with an empty or null text field.
/// </summary>
public sealed record IndexMetadata(string Name, IReadOnlyList<FieldMetadata> Fields, bool Unique);

/// <summary>Where a numbered field's series comes from: the text field of the setup table that stores its code.</summary>
public sealed record NumberSeriesMetadata(TableMetadata Setup, FieldMetadata SetupField);
