using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Globalization;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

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
