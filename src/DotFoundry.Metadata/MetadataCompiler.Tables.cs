using System.Reflection;
using DotFoundry.Globalization;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

public static partial class MetadataCompiler
{
    /// <summary>
    /// Reads the extensions and their tables into the given lists; returns the tables marked as removed, whose data an
    /// upgrade may still have to move.
    /// </summary>
    private static List<(string Schema, string Name)> CompileTables(List<Assembly> ordered, List<ExtensionMetadata> extensions, List<TableMetadata> tables,
        Dictionary<Type, TableMetadata> tablesByType, Dictionary<string, Type> typeNames, List<MetadataError> errors)
    {
        var removedTables = new List<(string Schema, string Name)>();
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
        return removedTables;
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

    private static void CompileTableExtensions(List<ExtensionMetadata> extensions, List<TableMetadata> tables, Dictionary<Type, TableMetadata> tablesByType,
        Dictionary<string, Type> typeNames, List<MetadataError> errors)
    {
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
            errors.Add(new(MetadataErrorCodes.InvalidTableExtension, $"'{type.Name}' derives from TableExtension and needs [ExtendsTable<...>].", type.FullName));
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
}
