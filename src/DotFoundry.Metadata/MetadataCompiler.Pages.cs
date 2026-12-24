using System.Reflection;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

public static partial class MetadataCompiler
{
    /// <summary>The pages with their actions and what the page extensions add to them.</summary>
    private static List<PageMetadata> CompilePages(List<ExtensionMetadata> extensions, Dictionary<Type, TableMetadata> tablesByType, Dictionary<string, Type> typeNames,
        Dictionary<Type, UsageCategoryMetadata> usageCategories, List<MetadataError> errors)
    {
        var pages = new List<PageMetadata>();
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
        foreach (var page in pages)
            ValidateShortcutKeys(page, actions[page.ClrType], errors);
        return pages.Select(p => ResolvePageValidations(p with { Actions = actions[p.ClrType], Layout = WithoutHiddenColumns(layouts[p.ClrType]), ExtendedBy = extenders[p.ClrType] }, errors)).ToList();
    }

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

        var variables = CompileVariables(type, table, layout, errors);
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
        foreach (var named in type.GetCustomAttributesData().Where(a => typeof(PageAttribute).IsAssignableFrom(a.AttributeType)).SelectMany(a => a.NamedArguments))
            if (named.MemberName is nameof(PageAttribute.ExcelExport) or nameof(PageAttribute.ExcelImport) && named.TypedValue.Value is true && !listLike)
                errors.Add(new(MetadataErrorCodes.InvalidExcelPage, $"Page '{type.Name}' has {named.MemberName} = true, which is only allowed on an internal ListPage or ListPartPage (it is a {definition.Kind} page{(pageAttribute?.Access is PageAccess.Public or PageAccess.Embedded ? $", {pageAttribute.Access}" : "")}).", type.FullName));

        return new PageMetadata(type, type.FullName!, Caption(type), definition.Kind, table, extension, layout,
            pageAttribute?.Category ?? UsageCategory.None) { CustomCategory = ResolveUsageCategory(pageAttribute?.CategoryType, $"Page '{type.Name}'", type.FullName!, usageCategories, errors), DelayedInsert = delayedInsert, SourceAboutText = pageAttribute?.AboutText, Personalizable = definition.Kind != PageKind.Wizard && (pageAttribute?.Personalizable ?? true), ExcelExport = listLike && (pageAttribute?.ExcelExport ?? true), ExcelImport = listLike && (pageAttribute?.ExcelImport ?? true), IsPublic = pageAttribute?.Access == PageAccess.Public, IsEmbeddable = pageAttribute?.Access == PageAccess.Embedded, Variables = variables, HandlesRecords = HandlesRecords(type, table.ClrType), State = CompileState(type, errors),
            OnOpenPage = typeof(IOnOpenPage).IsAssignableFrom(type), OnNewRecord = Implements(type, typeof(IOnNewRecord<>)), OnQueryClosePage = Implements(type, typeof(IOnQueryClosePage<>)),
            Api = definition.Kind == PageKind.Api ? CompileApi(type, table, layout, errors) : null };
    }

    private static bool HandlesRecords(Type page, Type entity)
        => page.IsAssignableTo(typeof(IAfterGetRecord<>).MakeGenericType(entity)) || page.IsAssignableTo(typeof(IAfterGetRecords<>).MakeGenericType(entity));

    /// <summary>
    /// The page variables (<see cref="PageVariableAttribute"/>) as read-only fields, and their rules: supported type,
    /// name different from the table fields, only on this page, outside the filter pane and calculated by the page (DF0084).
    /// </summary>
    private static List<FieldMetadata> CompileVariables(Type type, TableMetadata table, PageLayout layout, List<MetadataError> errors)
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
        if (anchor is not null && placed.First)
        {
            errors.Add(new(MetadataErrorCodes.InvalidPageExtension, $"'{type.Name}' places '{placed.Field.Property.Name}' with First() and next to '{anchor.Name}'; use one of them.", type.FullName));
            return;
        }
        if (anchor is null)
        {
            fields.Insert(placed.First ? 0 : fields.Count, placed.Field);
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
}
