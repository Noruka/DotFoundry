using System.ComponentModel.DataAnnotations;
using NotMappedAttribute = System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

public static partial class MetadataCompiler
{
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
                if (isKey || property.IsDefined(typeof(TableRelationAttribute)))
                    errors.Add(new(MetadataErrorCodes.InvalidFilter, $"FlowFilter field '{type.Name}.{property.Name}' cannot be a key, a calculated field or a relation.", $"{type.FullName}.{property.Name}"));
                else if (clrType.IsValueType && Nullable.GetUnderlyingType(clrType) is null)
                    errors.Add(new(MetadataErrorCodes.InvalidFilter, $"FlowFilter field '{type.Name}.{property.Name}' must be nullable ({TypeName(clrType)}?): it has no value of its own.", $"{type.FullName}.{property.Name}"));
                isRequired = false;
            }
            if (computed)
            {
                if (isKey || flowFilter || property.IsDefined(typeof(TableRelationAttribute)))
                    errors.Add(new(MetadataErrorCodes.InvalidComputedField,
                        $"Field '{type.Name}.{property.Name}' has [Computed]; a computed field cannot be a key, a FlowFilter or a relation.",
                        $"{type.FullName}.{property.Name}"));
                isRequired = false;
            }
            var media = property.GetCustomAttribute<MediaAttribute>() is not null;
            if (media && (clrType != typeof(Guid?) || isKey || flowFilter || property.IsDefined(typeof(TableRelationAttribute))))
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
                && (isKey || flowFilter || property.IsDefined(typeof(TableRelationAttribute))
                    || property.GetCustomAttribute<UniqueAttribute>() is not null))
                errors.Add(new(MetadataErrorCodes.InvalidJsonField,
                    $"Field '{type.Name}.{property.Name}' is a JSON document (jsonb); it cannot be a key, a relation, a calculated field, a FlowFilter or unique. Filter by its keys instead ({property.Name}/key).",
                    $"{type.FullName}.{property.Name}"));
            var rules = CompileRules(type, property, underlying, flowFilter || computed, errors);
            var noChangeLog = property.GetCustomAttribute<NoChangeLogAttribute>() is not null;
            if (noChangeLog && (flowFilter || computed))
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
                  DecimalPlaces = rules.Decimals, BlankZero = rules.BlankZero, NoChangeLog = noChangeLog, IsSecret = rules.Secret, IsComputed = computed,
                  SourceToolTip = property.GetCustomAttribute<ToolTipAttribute>()?.Text });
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

    /// <summary>Relations, FlowFields, number series, computed fields and field rules, in the order each one needs the previous.</summary>
    private static void ResolveFields(List<TableMetadata> tables, Dictionary<Type, TableMetadata> tablesByType, List<MetadataError> errors, List<MetadataError> warnings)
    {
        var computedDefinitions = tables.ToDictionary(t => t, t => ComputedDefinitions(t, errors));
        ResolveAllRelations(tables, tablesByType, errors, warnings);
        foreach (var table in tables)
            ResolveFlows(table, computedDefinitions[table], tablesByType, errors);
        CheckFlowSources(tables, errors);
        foreach (var table in tables)
            ResolveNumberSeries(table, tablesByType, errors);
        // Computed fields, once the FlowFields a Sql expression can use are known.
        foreach (var table in tables)
            ResolveComputed(table, computedDefinitions[table], errors);
        // Field rules and change reactions, once fields and their calculated kind are known.
        ResolveValidations(tables, errors);
        // A FlowField sums or filters in SQL: it cannot rely on a computed field that only exists in memory.
        foreach (var field in tables.SelectMany(t => t.Fields).Where(f => f.Flow is not null))
        {
            var memory = new[] { field.Flow!.SourceField }.Concat(field.Flow.Filters.Select(f => f.SourceField)).FirstOrDefault(f => f is { IsInMemory: true });
            if (memory is not null)
                errors.Add(new(MetadataErrorCodes.MemoryComputedInQuery,
                    $"FlowField '{field.Owner.ClrType.Name}.{field.Property.Name}' uses '{memory.Owner.ClrType.Name}.{memory.Property.Name}', a computed field calculated in memory; a FlowField is calculated in SQL (use .Sql for that field).",
                    $"{field.Owner.ClrType.FullName}.{field.Property.Name}"));
        }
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

    /// <summary>
    /// The table's computed fields: runs its <c>IComputedFields&lt;T&gt;.Computed</c>, matches each definition
    /// with its <c>[Computed]</c> field and checks the <c>Sql</c> expressions (which fields they use and that they form no cycle).
    /// </summary>
    private static void ResolveComputed(TableMetadata table, List<ComputedDefinition>? definitions, List<MetadataError> errors)
    {
        var type = table.ClrType;
        var computed = table.Fields.Where(f => f.IsComputed).ToList();
        if (definitions is null)
        {
            if (!type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IComputedFields<>)))
                foreach (var field in computed)
                    errors.Add(new(MetadataErrorCodes.MissingComputedDefinition,
                        $"Field '{type.Name}.{field.Property.Name}' has [Computed] but {type.Name} does not implement IComputedFields<{type.Name}> to define how it is calculated.",
                        $"{type.FullName}.{field.Property.Name}"));
            return;
        }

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
            if (definition.Definitions > 1 || field.Computed is not null || definition.Kind != ComputedKind.Flow && field.Flow is not null)
            {
                errors.Add(new(MetadataErrorCodes.InvalidComputedField, $"Computed field '{type.Name}.{field.Property.Name}' is defined more than once.", where));
                continue;
            }
            if (definition.Kind == ComputedKind.None)
            {
                errors.Add(new(MetadataErrorCodes.MissingComputedDefinition,
                    $"Computed field '{type.Name}.{field.Property.Name}' has no definition: add .Sql(…), a FlowField (.Sum(…), .Count(…)…), .Value(…), .ValueAsync(…) or .Batch(…).", where));
                continue;
            }
            // FlowFields were compiled with the relations (ResolveFlows).
            if (definition.Kind == ComputedKind.Flow)
                continue;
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
        foreach (var field in computed.Where(f => f.Computed is null && f.Flow is null && definitions.All(d => d.Property.Name != f.Property.Name)))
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

    private static bool IsNotNullReference(PropertyInfo property)
    {
        lock (NullabilityLock)
            return Nullability.Create(property).WriteState == NullabilityState.NotNull;
    }
}
