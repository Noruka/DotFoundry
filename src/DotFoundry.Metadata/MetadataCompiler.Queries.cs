using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;
using DotFoundry.Pages;
using DotFoundry.Queries;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>
/// Las consultas declarativas (03/12/2026, punto 3.5 del repaso): cada <see cref="QueryDefinition{TRow}"/> se compila como una
/// tabla de solo lectura (su fila) con un <see cref="QueryMetadata"/>. Códigos <c>DF0270</c>–<c>DF0278</c>.
/// </summary>
public static partial class MetadataCompiler
{
    /// <summary>Cuántos elementos de datos admite una consulta (la capa de datos los lleva en una fila intermedia de ese tamaño).</summary>
    public const int MaxQueryDataItems = 8;

    private static readonly HashSet<Type> NumericTypes = [typeof(int), typeof(long), typeof(short), typeof(decimal), typeof(double), typeof(float)];
    private static readonly HashSet<Type> DateTypes = [typeof(DateOnly), typeof(DateTime), typeof(DateTimeOffset)];

    private static IEnumerable<Type> QueryTypes(Assembly assembly) =>
        SafeTypes(assembly).Where(t => t is { IsClass: true, IsAbstract: false } && typeof(QueryDefinition).IsAssignableFrom(t));

    private static IEnumerable<Type> QueryRowTypes(Assembly assembly) =>
        SafeTypes(assembly).Where(t => t is { IsClass: true, IsAbstract: false } && typeof(QueryRow).IsAssignableFrom(t));

    /// <summary>Las consultas de todas las extensiones, cuando ya están todas las tablas: se añaden a <paramref name="tables"/> como filas.</summary>
    private static void CompileQueries(List<ExtensionMetadata> extensions, List<TableMetadata> tables, Dictionary<Type, TableMetadata> tablesByType,
        Dictionary<string, Assembly> typeNames, List<MetadataError> errors)
    {
        var rows = new Dictionary<Type, Type>();
        foreach (var extension in extensions)
        {
            foreach (var type in QueryTypes(extension.Assembly))
            {
                if (!RegisterTypeName(type, extension.Assembly, typeNames, errors)) continue;
                var table = CompileQuery(type, extension, tablesByType, rows, errors);
                if (table is null) continue;
                tables.Add(table);
                tablesByType[table.ClrType] = table;
            }
            foreach (var row in QueryRowTypes(extension.Assembly).Where(r => !rows.ContainsKey(r)))
                errors.Add(new(MetadataErrorCodes.InvalidQueryRow, $"'{row.Name}' is a QueryRow but no QueryDefinition<{row.Name}> uses it.", row.FullName));
        }
    }

    private static TableMetadata? CompileQuery(Type type, ExtensionMetadata extension, Dictionary<Type, TableMetadata> tablesByType, Dictionary<Type, Type> rows, List<MetadataError> errors)
    {
        void Error(string code, string message) => errors.Add(new(code, $"Query '{type.Name}': {message}", type.FullName));

        var attribute = type.GetCustomAttribute<QueryAttribute>();
        if (attribute is null)
        {
            Error(MetadataErrorCodes.InvalidQueryRow, $"it needs [Query(\"{Identifiers.ToSnakeCase(type.Name.EndsWith("Query", StringComparison.Ordinal) ? type.Name[..^5] : type.Name)}\")].");
            return null;
        }
        if (!Identifiers.IsValid(attribute.Name))
            Error(MetadataErrorCodes.InvalidQueryRow, $"the name '{attribute.Name}' must be snake_case (^[a-z][a-z0-9_]*$) and at most {Identifiers.MaxLength} characters.");

        QueryDefinition definition;
        QueryLayout layout;
        try
        {
            definition = (QueryDefinition)Activator.CreateInstance(type)!;
            layout = definition.Describe();
        }
        catch (Exception e)
        {
            var inner = e is TargetInvocationException { InnerException: { } cause } ? cause : e;
            Error(MetadataErrorCodes.InvalidQueryRow, $"Build failed: {inner.Message}");
            return null;
        }

        var rowType = definition.RowType;
        if (rows.TryGetValue(rowType, out var other))
        {
            Error(MetadataErrorCodes.InvalidQueryRow, $"its row {rowType.Name} is already used by {other.Name}; each query has its own row.");
            return null;
        }
        rows[rowType] = type;
        if (rowType.Assembly != type.Assembly)
            Error(MetadataErrorCodes.InvalidQueryRow, $"its row {rowType.Name} is declared in another assembly; declare it next to the query.");

        // Los campos: SystemId (la clave, que calcula la capa de datos) y una propiedad por columna o campo de filtro.
        var filterFields = layout.FilterFields.Select(f => f.Field.Name).ToHashSet(StringComparer.Ordinal);
        var fields = new List<FieldMetadata>();
        var systemId = typeof(TableEntity).GetProperty(nameof(TableEntity.SystemId))!;
        fields.Add(new FieldMetadata(systemId, "system_id", nameof(TableEntity.SystemId), typeof(Guid), IsKey: true, IsRequired: true, MaxLength: null, IsSystem: true, Obsolete: null));
        var declared = rowType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.DeclaringType != typeof(TableEntity) && p.DeclaringType != typeof(QueryRow) && p.GetIndexParameters().Length == 0 && p.GetCustomAttribute<NotMappedAttribute>() is null);
        foreach (var property in declared)
        {
            var where = $"{rowType.FullName}.{property.Name}";
            if (!property.CanRead || !property.CanWrite || property.SetMethod?.IsPublic != true)
            {
                errors.Add(new(MetadataErrorCodes.InvalidQueryRow, $"Query row property '{rowType.Name}.{property.Name}' needs a public get and set.", where));
                continue;
            }
            var underlying = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if ((!SupportedTypes.Contains(underlying) && !EnumMetadata.IsEnum(underlying)) || underlying == typeof(byte[]) || underlying == typeof(System.Text.Json.JsonDocument))
            {
                errors.Add(new(MetadataErrorCodes.InvalidQueryRow, $"Query row property '{rowType.Name}.{property.Name}' has type {TypeName(property.PropertyType)}, which a query column cannot have.", where));
                continue;
            }
            var name = property.GetCustomAttribute<FieldAttribute>()?.Name ?? Identifiers.ToSnakeCase(property.Name);
            var flowFilter = filterFields.Contains(property.Name);
            fields.Add(new FieldMetadata(property, name, property.GetCustomAttribute<CaptionAttribute>()?.Key ?? property.Name, property.PropertyType, IsKey: false,
                IsRequired: !flowFilter && property.PropertyType.IsValueType && Nullable.GetUnderlyingType(property.PropertyType) is null,
                MaxLength: null, IsSystem: false, Obsolete: null) { IsFlowFilter = flowFilter, BlankZero = property.GetCustomAttribute<BlankZeroAttribute>() is not null,
                DecimalPlaces = property.GetCustomAttribute<DecimalPlacesAttribute>() is { } places && places.Min >= 0 && places.Max <= 18 && places.Min <= places.Max ? new FieldDecimals(places.Min, places.Max) : null });
        }

        var table = new TableMetadata(rowType, attribute.Name, extension, rowType.GetCustomAttribute<CaptionAttribute>()?.Key ?? type.GetCustomAttribute<CaptionAttribute>()?.Key ?? rowType.Name,
            fields, null, dataPerCompany: false);
        table.Query = CompileQueryLayout(type, table, layout, tablesByType, errors);
        return table;
    }

    private static QueryMetadata CompileQueryLayout(Type type, TableMetadata row, QueryLayout layout, Dictionary<Type, TableMetadata> tablesByType, List<MetadataError> errors)
    {
        void Error(string code, string message) => errors.Add(new(code, $"Query '{type.Name}': {message}", type.FullName));

        // Los elementos de datos: el primero es el From; cada Join cuelga de uno anterior.
        var items = new List<QueryDataItemMetadata>();
        if (layout.DataItems.Count == 0)
            Error(MetadataErrorCodes.InvalidQueryDataItem, "it reads no table; start with q.From<T>().");
        if (layout.DataItems.Count > MaxQueryDataItems)
            Error(MetadataErrorCodes.InvalidQueryDataItem, $"it reads {layout.DataItems.Count} tables; a query reads at most {MaxQueryDataItems}.");
        foreach (var item in layout.DataItems)
        {
            if (item.Parent is null && item.Index > 0)
                Error(MetadataErrorCodes.InvalidQueryDataItem, $"it has two From (the second reads {item.Table.Name}); join further tables to an earlier one with Join.");
            var table = tablesByType.GetValueOrDefault(item.Table);
            if (table is null)
            {
                Error(MetadataErrorCodes.InvalidQueryDataItem, $"it reads {item.Table.Name}, which is not a table of an installed extension.");
                continue;
            }
            if (table.IsVirtual || table.IsExtension || table.IsQuery)
            {
                Error(MetadataErrorCodes.InvalidQueryDataItem, $"it reads {item.Table.Name}, which is {(table.IsVirtual ? "a virtual table" : table.IsExtension ? "a table extension" : "another query")}; a query reads tables stored in PostgreSQL.");
                continue;
            }
            var parent = item.Parent is { } p ? items.FirstOrDefault(i => i.Index == p) : null;
            var links = new List<(FieldMetadata, FieldMetadata)>();
            if (item.Parent is not null)
            {
                if (parent is null)
                    Error(MetadataErrorCodes.InvalidQueryJoin, $"{item.Table.Name} is joined to a table that is not in the query.");
                if (item.Join == QueryJoin.Cross && item.Links.Count > 0)
                    Error(MetadataErrorCodes.InvalidQueryJoin, $"the cross join of {item.Table.Name} has On; a cross join pairs every row without a condition.");
                if (item.Join != QueryJoin.Cross && item.Links.Count == 0)
                    Error(MetadataErrorCodes.InvalidQueryJoin, $"the join of {item.Table.Name} has no On; say which fields must match (or use QueryJoin.Cross).");
                foreach (var link in item.Links)
                {
                    var field = Column(table, link.Field);
                    var other = parent is null ? null : Column(parent.Table, link.ParentField);
                    if (field is null || (parent is not null && other is null))
                        Error(MetadataErrorCodes.InvalidQueryJoin, $"the join of {item.Table.Name} uses {(field is null ? $"{item.Table.Name}.{link.Field.Name}" : $"{parent!.Table.ClrType.Name}.{link.ParentField.Name}")}, which is not a column of its table.");
                    else if (other is not null && NotNull(field.ClrType) != NotNull(other.ClrType))
                        Error(MetadataErrorCodes.InvalidQueryJoin, $"the join of {item.Table.Name} matches {field.Property.Name} ({TypeName(field.ClrType)}) with {other.Property.Name} ({TypeName(other.ClrType)}); the types must be the same.");
                    else if (other is not null)
                        links.Add((field, other));
                }
            }
            var filters = new List<QueryFieldFilter>();
            foreach (var filter in item.Filters)
            {
                var field = table.FindField(filter.Field);
                if (field is null || field.IsFlowFilter || field.IsInMemory || field.IsExtensionField)
                    Error(MetadataErrorCodes.InvalidQueryFilter, $"the filter on {item.Table.Name}.{filter.Field.Name} is not on a field of the table that can be filtered in SQL.");
                else if (FilterExpression.Validate(filter.Filter, field.ClrType, field.Enum) is { } problem)
                    Error(MetadataErrorCodes.InvalidQueryFilter, $"the filter '{filter.Filter}' on {item.Table.Name}.{field.Property.Name} is not valid: {problem}");
                else
                    filters.Add(new QueryFieldFilter(field, filter.Filter));
            }
            items.Add(new QueryDataItemMetadata(item.Index, table, item.Parent, item.Join, links, filters)
            {
                Optional = item.Join == QueryJoin.Left || parent?.Optional == true,
            });
        }
        QueryDataItemMetadata? Item(int? index) => index is { } i ? items.FirstOrDefault(d => d.Index == i) : null;

        // Las columnas: cada propiedad de la fila, una vez, con un origen de su tipo.
        var columns = new List<QueryColumnMetadata>();
        foreach (var column in layout.Columns)
        {
            var field = row.FindField(column.Column);
            var name = $"{row.ClrType.Name}.{column.Column.Name}";
            if (field is null || field.IsSystem)
            {
                Error(MetadataErrorCodes.InvalidQueryColumn, $"'{column.Column.Name}' is not a property of the row {row.ClrType.Name}.");
                continue;
            }
            if (columns.Any(c => c.Field == field) || field.IsFlowFilter)
            {
                Error(MetadataErrorCodes.InvalidQueryColumn, $"{name} is declared twice (as two columns, or as a column and a filter field).");
                continue;
            }
            var item = Item(column.DataItem);
            if (column.DataItem is not null && item is null)
                continue;
            FieldMetadata? source = null;
            if (column.Method != QueryColumnMethod.Count)
            {
                source = item is null || column.Source is null ? null : Column(item.Table, column.Source);
                if (source is null)
                {
                    Error(MetadataErrorCodes.InvalidQueryColumn, $"{name} reads {column.Source?.DeclaringType?.Name}.{column.Source?.Name}, which is not a column of its table (calculated fields, JSON and table extension fields are not query columns).");
                    continue;
                }
                var problem = ColumnProblem(column.Method, column.Part, field.ClrType, source.ClrType, item!.Optional);
                if (problem is not null)
                {
                    Error(MetadataErrorCodes.InvalidQueryColumn, $"{name} ({TypeName(field.ClrType)}) {problem}");
                    continue;
                }
                if (column.Method is QueryColumnMethod.Group or QueryColumnMethod.Min or QueryColumnMethod.Max && column.Part is null && source.Enum is { } values)
                    field.Enum = values;
            }
            else if (NotNull(field.ClrType) != typeof(int) && NotNull(field.ClrType) != typeof(long))
            {
                Error(MetadataErrorCodes.InvalidQueryColumn, $"{name} ({TypeName(field.ClrType)}) counts rows; it must be int or long.");
                continue;
            }
            columns.Add(new QueryColumnMetadata(field, column.Method, column.DataItem, source, column.Part));
        }

        var filterFields = new List<QueryFilterFieldMetadata>();
        foreach (var filter in layout.FilterFields)
        {
            var field = row.FindField(filter.Field);
            var item = Item(filter.DataItem);
            if (field is null || item is null) continue;
            var source = Column(item.Table, filter.Source);
            if (source is null)
                Error(MetadataErrorCodes.InvalidQueryFilter, $"the filter field {field.Property.Name} filters {filter.Source.DeclaringType?.Name}.{filter.Source.Name}, which is not a field of its table that can be filtered in SQL.");
            else if (field.ClrType.IsValueType && Nullable.GetUnderlyingType(field.ClrType) is null)
                Error(MetadataErrorCodes.InvalidQueryFilter, $"the filter field {field.Property.Name} must be nullable ({TypeName(field.ClrType)}?): it has no value of its own.");
            else if (NotNull(field.ClrType) != NotNull(source.ClrType))
                Error(MetadataErrorCodes.InvalidQueryFilter, $"the filter field {field.Property.Name} ({TypeName(field.ClrType)}) filters {source.Property.Name} ({TypeName(source.ClrType)}); the types must be the same.");
            else
            {
                if (source.Enum is { } values) field.Enum = values;
                filterFields.Add(new QueryFilterFieldMetadata(field, filter.DataItem, source));
            }
        }

        foreach (var field in row.Fields.Where(f => !f.IsSystem && columns.All(c => c.Field != f) && filterFields.All(c => c.Field != f) && !f.IsFlowFilter))
            Error(MetadataErrorCodes.InvalidQueryColumn, $"{row.ClrType.Name}.{field.Property.Name} has no column; declare it with Group, Sum, Count… or mark it [NotMapped].");

        var having = new List<QueryFieldFilter>();
        foreach (var filter in layout.Having)
        {
            var field = row.FindField(filter.Field);
            if (field is null || columns.All(c => c.Field != field))
                Error(MetadataErrorCodes.InvalidQueryFilter, $"q.Where filters {filter.Field.Name}, which is not a column of the query.");
            else if (FilterExpression.Validate(filter.Filter, field.ClrType, field.Enum) is { } problem)
                Error(MetadataErrorCodes.InvalidQueryFilter, $"the filter '{filter.Filter}' on {field.Property.Name} is not valid: {problem}");
            else
                having.Add(new QueryFieldFilter(field, filter.Filter));
        }

        var order = new List<(FieldMetadata, bool)>();
        foreach (var level in layout.Order)
        {
            var field = row.FindField(level.Column);
            if (field is null || columns.All(c => c.Field != field))
                Error(MetadataErrorCodes.InvalidQueryOrder, $"OrderBy uses {level.Column.Name}, which is not a column of the query.");
            else
                order.Add((field, level.Descending));
        }
        if (layout.Top is { } top && top <= 0)
            Error(MetadataErrorCodes.InvalidQueryOrder, $"Top({top}) must be a positive number of rows.");

        return new QueryMetadata(type, items, columns, filterFields, having, order, layout.Top is > 0 ? layout.Top : null);
    }

    /// <summary>Un campo de la tabla que es columna de PostgreSQL (ni calculado, ni de extensión, ni JSON), o null.</summary>
    private static FieldMetadata? Column(TableMetadata table, PropertyInfo property)
        => table.FindField(property) is { IsStored: true, IsExtensionField: false } field && NotNull(field.ClrType) != typeof(System.Text.Json.JsonDocument) && NotNull(field.ClrType) != typeof(byte[]) ? field : null;

    /// <summary>Por qué una columna de tipo <paramref name="column"/> no puede calcularse así desde <paramref name="source"/>, o null.</summary>
    private static string? ColumnProblem(QueryColumnMethod method, DatePart? part, Type column, Type source, bool optional)
    {
        var target = NotNull(column);
        var from = NotNull(source);
        var nullable = !column.IsValueType || Nullable.GetUnderlyingType(column) is not null;
        // De un elemento que puede faltar, o de un campo anulable, el valor puede ser nulo.
        var mayBeNull = optional || Nullable.GetUnderlyingType(source) is not null;
        switch (method)
        {
            case QueryColumnMethod.Group when part is not null:
                if (!DateTypes.Contains(from)) return $"takes the {part} of {TypeName(source)}, which is not a date.";
                if (target != typeof(int)) return $"takes the {part} of a date; it must be int or int?.";
                return mayBeNull && !nullable ? $"can be empty (the date is nullable or its table is left joined); make it int?." : null;
            case QueryColumnMethod.Group or QueryColumnMethod.Min or QueryColumnMethod.Max:
                if (target != from) return $"reads a {TypeName(source)}; the types must be the same.";
                return mayBeNull && !nullable ? $"can be empty (the source is nullable or its table is left joined); make it {TypeName(target)}?." : null;
            case QueryColumnMethod.Sum:
                if (!NumericTypes.Contains(from)) return $"adds up a {TypeName(source)}, which is not a number.";
                return target != from ? $"adds up a {TypeName(source)}; the types must be the same." : null;
            case QueryColumnMethod.Average:
                if (!NumericTypes.Contains(from)) return $"averages a {TypeName(source)}, which is not a number.";
                if (target != typeof(decimal) && target != typeof(double) && target != typeof(float)) return "is an average; it must be decimal, double or float.";
                return mayBeNull && !nullable ? $"can be empty (its table is left joined); make it {TypeName(target)}?." : null;
            default:
                return null;
        }
    }

    /// <summary>
    /// Las páginas sobre una consulta (<c>DF0276</c>): listas, subpáginas de lista, FactBoxes y páginas API de solo lectura; y el
    /// drill-down de cualquier lista (<c>DF0278</c>).
    /// </summary>
    private static void ValidateQueryPages(IEnumerable<PageMetadata> pages, Dictionary<Type, PageMetadata> pagesByType, List<MetadataError> errors)
    {
        foreach (var page in pages)
        {
            if (page.Table.IsQuery)
            {
                if (page.Kind is not (PageKind.List or PageKind.ListPart or PageKind.FactBox or PageKind.Api))
                    errors.Add(new(MetadataErrorCodes.InvalidQueryPage, $"Page '{page.ClrType.Name}' is a {page.Kind} over the query row {page.Table.ClrType.Name}; a query is read-only and only has lists, list parts, FactBoxes and API pages.", page.Name));
                else if (page.DelayedInsert || page.Layout.CardPageType is not null || page.Layout.Attachments || page.Layout.ChangeLog || page.IsPublic)
                    errors.Add(new(MetadataErrorCodes.InvalidQueryPage, $"Page '{page.ClrType.Name}' over the query row {page.Table.ClrType.Name} has {(page.DelayedInsert ? "DelayedInsert" : page.Layout.CardPageType is not null ? "a card page" : page.IsPublic ? "public access" : "attachments or the change log")}; a query is read-only and has no stored rows.", page.Name));
            }
            if (page.Layout.DrillDown is not { } drill) continue;
            void Error(string message) => errors.Add(new(MetadataErrorCodes.InvalidQueryDrillDown, $"Page '{page.ClrType.Name}' drills down to '{drill.Page.Name}' {message}.", page.Name));
            if (page.Kind != PageKind.List)
                Error("but only a list drills down");
            else if (page.Layout.CardPageType is not null || page.Layout.OpensCard is not null)
                Error("and also opens a card; a row click does one thing");
            else if (pagesByType.GetValueOrDefault(drill.Page) is not { Kind: PageKind.List } target)
                Error("which is not an installed list");
            else if (drill.Links.Count == 0)
                Error("without Link; say which fields of the list are filtered by the row");
            else
            {
                foreach (var link in drill.Links)
                {
                    var to = target.Table.FindField(link.Target);
                    var from = page.Table.FindField(link.Row);
                    if (to is null || from is null)
                        Error($"by {(to is null ? $"{target.Table.ClrType.Name}.{link.Target.Name}" : $"{page.Table.ClrType.Name}.{link.Row.Name}")}, which is not a field of its table");
                    else if (NotNull(to.ClrType) != NotNull(from.ClrType))
                        Error($"filtering {to.Property.Name} ({TypeName(to.ClrType)}) by {from.Property.Name} ({TypeName(from.ClrType)}); the types must be the same");
                }
            }
        }
    }
}
