using System.Linq.Expressions;
using System.Reflection;
using System.Text.RegularExpressions;
using DotFoundry.Pages;
using DotFoundry.Reports;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>Reports: dataset, options, layouts and their placement on pages. Codes <c>DF0250</c>–<c>DF0256</c>.</summary>
public static partial class MetadataCompiler
{
    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,49}$")]
    private static partial Regex ReportName();

    /// <summary>Characters Excel does not allow in a sheet name.</summary>
    private static readonly char[] SheetForbidden = ['[', ']', ':', '*', '?', '/', '\\'];

    private static IEnumerable<Type> ReportTypes(Assembly assembly) =>
        SafeTypes(assembly).Where(t => t is { IsClass: true, IsAbstract: false } && typeof(ReportBase).IsAssignableFrom(t));

    private static List<ReportMetadata> CompileReports(IEnumerable<ExtensionMetadata> extensions, Dictionary<Type, TableMetadata> tables, Dictionary<string, Assembly> typeNames, Dictionary<Type, UsageCategoryMetadata> usageCategories, List<MetadataError> errors)
    {
        var reports = new List<ReportMetadata>();
        foreach (var extension in extensions)
        {
            foreach (var type in ReportTypes(extension.Assembly))
            {
                if (!RegisterTypeName(type, extension.Assembly, typeNames, errors)) continue;
                var report = CompileReport(type, extension, tables, usageCategories, errors);
                if (report is null) continue;
                if (reports.FirstOrDefault(r => r.Name == report.Name) is { } other)
                {
                    errors.Add(new(MetadataErrorCodes.InvalidReport, $"Report name '{report.Name}' is declared by {other.ClrType.FullName} and {type.FullName}.", type.FullName));
                    continue;
                }
                reports.Add(report);
            }
        }
        return reports;
    }

    private static ReportMetadata? CompileReport(Type type, ExtensionMetadata extension, Dictionary<Type, TableMetadata> tables, Dictionary<Type, UsageCategoryMetadata> usageCategories, List<MetadataError> errors)
    {
        var where = type.FullName;
        var attribute = type.GetCustomAttribute<ReportAttribute>();
        if (attribute is null)
        {
            errors.Add(new(MetadataErrorCodes.InvalidReport, $"'{type.Name}' derives from ReportDefinition and needs [Report(\"name\")].", where));
            return null;
        }
        if (!ReportName().IsMatch(attribute.Name))
        {
            errors.Add(new(MetadataErrorCodes.InvalidReport, $"Report name '{attribute.Name}' of {type.Name} is invalid: 1 to 50 lowercase letters, digits, '-' or '_', starting with a letter or digit.", where));
            return null;
        }
        if (type.GetConstructor(Type.EmptyTypes) is null)
        {
            errors.Add(new(MetadataErrorCodes.InvalidReport, $"Report {type.Name} needs a public parameterless constructor.", where));
            return null;
        }
        ReportLayout layout;
        try
        {
            layout = ((ReportBase)Activator.CreateInstance(type)!).BuildLayout();
        }
        catch (Exception e)
        {
            errors.Add(new(MetadataErrorCodes.InvalidReport, $"'{type.Name}' could not declare its dataset or layouts: {e.GetBaseException().Message}", where));
            return null;
        }

        TableMetadata? options = null;
        if (layout.OptionsType != typeof(NoReportOptions))
        {
            if (tables.GetValueOrDefault(layout.OptionsType) is { IsVirtual: true, IsExtension: false } table)
                options = table;
            else
                errors.Add(new(MetadataErrorCodes.InvalidReportOptions, $"Report {type.Name} takes {layout.OptionsType.Name} as options; the options of a report are a row of a virtual table ([Table(..., Type = TableType.Virtual)]) or NoReportOptions.", where));
        }

        var count = errors.Count;
        if (layout.Items.Count == 0)
            errors.Add(new(MetadataErrorCodes.InvalidReportDataItem, $"Report {type.Name} declares no dataset: add dataset.Item<T>().", where));
        var seen = new HashSet<Type>();
        var items = layout.Items.Select(i => CompileReportItem(type, i, null, tables, seen, errors)).OfType<ReportItemMetadata>().ToList();
        var caption = type.GetCustomAttribute<CaptionAttribute>()?.Key ?? type.Name;
        var report = new ReportMetadata(type, attribute.Name, caption, attribute.Category, extension, options, items, layout.Pdf, layout.Excel, attribute.Background)
        {
            CustomCategory = ResolveUsageCategory(attribute.CategoryType, $"Report {type.Name}", where, usageCategories, errors),
        };
        if (errors.Count == count)
        {
            ValidatePdf(report, errors);
            ValidateExcel(report, errors);
        }
        return errors.Count == count ? report : null;
    }

    private static ReportItemMetadata? CompileReportItem(Type reportType, DataItemLayout layout, ReportItemMetadata? parent, Dictionary<Type, TableMetadata> tables, HashSet<Type> seen, List<MetadataError> errors)
    {
        var where = reportType.FullName;
        var entity = layout.EntityType;
        if (!tables.TryGetValue(entity, out var table) || table.IsExtension)
        {
            errors.Add(new(MetadataErrorCodes.InvalidReportDataItem, $"Report {reportType.Name} reads {entity.Name}, which is not an installed table (a table extension comes with its table).", where));
            return null;
        }
        if (!seen.Add(entity))
        {
            errors.Add(new(MetadataErrorCodes.InvalidReportDataItem, $"Report {reportType.Name} reads {entity.Name} twice; each table can appear once in a dataset.", where));
            return null;
        }
        var item = new ReportItemMetadata(table, layout.CaptionKey, reportType, parent is null ? 0 : parent.Depth + 1) { Parent = parent, Where = layout.Where, RequiredByParent = layout.RequiredByParent };
        if (parent is not null && layout.Link is not null)
            item.Link = ReportLink(reportType, layout.Link, parent.Table, table, errors);
        if (layout.Take is <= 0)
            errors.Add(new(MetadataErrorCodes.InvalidReportDataItem, $"Report {reportType.Name}: Take on {entity.Name} must be positive.", where));
        if (layout.RequiredByParent && parent is null)
            errors.Add(new(MetadataErrorCodes.InvalidReportDataItem, $"Report {reportType.Name}: RequiredByParent on {entity.Name}, which has no parent.", where));

        item.RequestFilters = [.. layout.RequestFilters.Select(f => ReportField(reportType, table, f, "RequestFilters", errors)).OfType<FieldMetadata>()];
        var order = layout.OrderBy.Select(o => (Field: ReportField(reportType, table, o.Field, "OrderBy", errors), o.Descending)).Where(o => o.Field is not null).Select(o => (o.Field!, o.Descending)).ToList();
        // Always ends with the key: the order is stable and batched reading neither repeats nor skips rows.
        foreach (var key in table.BusinessKey.Where(k => order.All(o => o.Item1 != k)))
            order.Add((key, false));
        item.OrderBy = order;
        item.Take = layout.Take;

        var computed = new List<ReportComputeLayout>();
        foreach (var compute in layout.Computed)
        {
            if (string.IsNullOrWhiteSpace(compute.Name) || computed.Any(c => c.Name == compute.Name) || table.FindField(compute.Name) is not null)
                errors.Add(new(MetadataErrorCodes.InvalidReportCompute, $"Report {reportType.Name}: the computed column '{compute.Name}' of {entity.Name} needs a name that no other column or field of the level uses.", where));
            else if (!IsReportValueType(compute.ValueType))
                errors.Add(new(MetadataErrorCodes.InvalidReportCompute, $"Report {reportType.Name}: the computed column '{compute.Name}' returns {TypeName(compute.ValueType)}; a column is text, a number, a date or time, a boolean, a Guid or an enum.", where));
            else
                computed.Add(compute);
        }
        item.Computed = computed;

        var fields = layout.Columns.Count > 0
            ? layout.Columns.Select(c => ReportField(reportType, table, c, "Columns", errors)).OfType<FieldMetadata>().ToList()
            : [.. table.AllFields.Where(f => !f.IsSystem && f.Obsolete is null && !f.IsMedia && !f.IsJson && !f.IsFlowFilter && !f.IsVariable)];
        item.Columns = [.. fields.Select(f => new ReportColumnMetadata(item, f, null)), .. computed.Select(c => new ReportColumnMetadata(item, null, c))];

        item.Children = [.. layout.Children.Select(c => CompileReportItem(reportType, c, item, tables, seen, errors)).OfType<ReportItemMetadata>()];
        return item;
    }

    /// <summary>A field of the chosen level's table with an expression; if it is not one (or cannot be filtered or sorted), <c>DF0254</c>.</summary>
    private static FieldMetadata? ReportField(Type reportType, TableMetadata table, LambdaExpression selector, string what, List<MetadataError> errors)
    {
        var body = selector.Body is UnaryExpression { NodeType: ExpressionType.Convert } unary ? unary.Operand : selector.Body;
        var field = body is MemberExpression { Member: PropertyInfo property } ? table.FindField(property) : null;
        if (field is null || field.IsMedia || field.IsJson || field.IsVariable || (what != "Columns" && field.IsFlowFilter))
        {
            errors.Add(new(MetadataErrorCodes.InvalidReportField, $"Report {reportType.Name}: {what} of {table.ClrType.Name} uses '{selector}', which is not a field of the table that can be {(what == "Columns" ? "shown" : what == "OrderBy" ? "sorted" : "filtered")}.", reportType.FullName));
            return null;
        }
        return field;
    }

    /// <summary>
    /// The link between a level and its parent: equalities between a child field and a parent field joined with <c>&amp;&amp;</c>. The
    /// child field is filtered in SQL, so it is a column; the parent field is read from the already loaded row.
    /// </summary>
    private static IReadOnlyList<(FieldMetadata, FieldMetadata)> ReportLink(Type reportType, LambdaExpression link, TableMetadata parent, TableMetadata child, List<MetadataError> errors)
    {
        var pairs = new List<(FieldMetadata, FieldMetadata)>();
        var parentParameter = link.Parameters[0];
        var childParameter = link.Parameters[1];
        var valid = true;
        void Fail(string why)
        {
            valid = false;
            errors.Add(new(MetadataErrorCodes.InvalidReportDataItem, $"Report {reportType.Name}: the link of {child.ClrType.Name} with {parent.ClrType.Name} ('{link}') {why}", reportType.FullName));
        }
        static Expression Strip(Expression e) => e is UnaryExpression { NodeType: ExpressionType.Convert } u ? u.Operand : e;
        void Walk(Expression body)
        {
            if (body.NodeType == ExpressionType.AndAlso && body is BinaryExpression both)
            {
                Walk(both.Left);
                Walk(both.Right);
                return;
            }
            if (body is not BinaryExpression { NodeType: ExpressionType.Equal } equal
                || Strip(equal.Left) is not MemberExpression { Member: PropertyInfo left, Expression: ParameterExpression leftOwner }
                || Strip(equal.Right) is not MemberExpression { Member: PropertyInfo right, Expression: ParameterExpression rightOwner }
                || leftOwner == rightOwner)
            {
                Fail("must compare fields of the child with fields of the parent with == joined by &&.");
                return;
            }
            var (childProperty, parentProperty) = leftOwner == childParameter ? (left, right) : (right, left);
            if ((leftOwner != childParameter && rightOwner != childParameter) || (leftOwner != parentParameter && rightOwner != parentParameter))
            {
                Fail("must compare fields of the child with fields of the parent.");
                return;
            }
            var childField = child.FindField(childProperty);
            var parentField = parent.FindField(parentProperty);
            if (childField is null || parentField is null || !childField.IsStored || childField.IsJson || childField.IsMedia)
            {
                Fail($"uses {childProperty.Name} or {parentProperty.Name}, which are not stored fields of their tables.");
                return;
            }
            if ((Nullable.GetUnderlyingType(childField.ClrType) ?? childField.ClrType) != (Nullable.GetUnderlyingType(parentField.ClrType) ?? parentField.ClrType))
            {
                Fail($"compares {childField.Key} ({TypeName(childField.ClrType)}) with {parentField.Key} ({TypeName(parentField.ClrType)}).");
                return;
            }
            pairs.Add((childField, parentField));
        }
        Walk(link.Body);
        return valid ? pairs : [];
    }

    private static bool IsReportValueType(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return EnumMetadata.IsEnum(type) || type == typeof(string) || type == typeof(bool) || type == typeof(Guid) || type == typeof(char)
            || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(TimeSpan)
            || type == typeof(byte) || type == typeof(short) || type == typeof(int) || type == typeof(long)
            || type == typeof(float) || type == typeof(double) || type == typeof(decimal);
    }

    private static void ValidatePdf(ReportMetadata report, List<MetadataError> errors)
    {
        var where = report.ClrType.FullName;
        void Fail(string message) => errors.Add(new(MetadataErrorCodes.InvalidReportLayout, $"Report {report.ClrType.Name}, PDF layout: {message}", where));
        var pdf = report.Pdf;
        if (pdf.MarginMm is < 0 or > 60)
            Fail($"margins of {pdf.MarginMm} mm; use 0 to 60.");
        if (pdf.IsDefault) return;
        if (pdf.Body.Count == 0)
            Fail("the body is empty; add titles, tables or sections, or call Default().");

        void Walk(IEnumerable<PdfElement> elements, ReportItemMetadata? current)
        {
            ReportItemMetadata? Level(Type entity)
            {
                var item = report.FindItem(entity);
                if (item is null)
                    Fail($"{entity.Name} is not in the dataset.");
                else if (item.Parent != current)
                    Fail(current is null ? $"{entity.Name} is not a first-level item of the dataset; place it inside ForEach<{item.Parent!.Table.ClrType.Name}>." : $"{entity.Name} is not a child of {current.Table.ClrType.Name} in the dataset.");
                else
                    return item;
                return null;
            }
            ReportColumnMetadata? Column(ReportColumnRef column)
            {
                var owner = current?.SelfAndAncestors.FirstOrDefault(i => i.Table.ClrType == column.EntityType);
                var found = owner?.FindColumn(column);
                if (found is null)
                    Fail($"'{column}' is not a field or computed column of {column.EntityType.Name} at this point of the layout.");
                return found;
            }
            foreach (var element in elements)
            {
                switch (element)
                {
                    case PdfTableElement table when Level(table.EntityType) is { } item:
                        foreach (var column in table.Columns)
                        {
                            var found = item.FindColumn(column.Column);
                            if (found is null)
                                Fail($"'{column.Column}' is not a field or computed column of {table.EntityType.Name}.");
                            else if (column.Total && !IsNumber(found.ValueType))
                                Fail($"the column '{column.Column}' of {table.EntityType.Name} has a total but is not a number.");
                            if (column.WidthMm is <= 0)
                                Fail($"the column '{column.Column}' of {table.EntityType.Name} needs a positive width.");
                        }
                        if (table.GroupBy is { } group && item.FindColumn(group) is null)
                            Fail($"GroupBy '{group}' is not a field of {table.EntityType.Name}.");
                        break;
                    case PdfForEachElement section when Level(section.EntityType) is { } item:
                        Walk(section.Body, item);
                        break;
                    case PdfFieldsElement fields:
                        foreach (var field in fields.Fields)
                            Column(field);
                        break;
                    case PdfImageElement image when Column(image.Field) is { } column:
                        if (column.Field is not { IsMedia: true })
                            Fail($"Image uses '{image.Field}', which is not a [Media] field.");
                        if (image.WidthMm <= 0)
                            Fail("an image needs a positive width.");
                        break;
                }
            }
        }
        Walk(pdf.Body, null);
    }

    private static void ValidateExcel(ReportMetadata report, List<MetadataError> errors)
    {
        var where = report.ClrType.FullName;
        void Fail(string message) => errors.Add(new(MetadataErrorCodes.InvalidReportLayout, $"Report {report.ClrType.Name}, Excel layout: {message}", where));
        var excel = report.Excel;
        if (excel.IsDefault) return;
        if (excel.Sheets.Count == 0)
            Fail("no sheets; add Sheet<T>() or call Default().");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sheet in excel.Sheets)
        {
            if (sheet.Name.Length is 0 or > 31 || sheet.Name.IndexOfAny(SheetForbidden) >= 0)
                Fail($"the sheet name '{sheet.Name}' must have 1 to 31 characters and none of [ ] : * ? / \\.");
            if (!names.Add(sheet.Name))
                Fail($"two sheets are named '{sheet.Name}'.");
            var item = report.FindItem(sheet.EntityType);
            if (item is null)
            {
                Fail($"the sheet '{sheet.Name}' lists {sheet.EntityType.Name}, which is not in the dataset.");
                continue;
            }
            foreach (var column in sheet.Columns)
            {
                var owner = item.SelfAndAncestors.FirstOrDefault(i => i.Table.ClrType == column.Column.EntityType);
                if (owner?.FindColumn(column.Column) is null)
                    Fail($"the sheet '{sheet.Name}' uses '{column.Column}' of {column.Column.EntityType.Name}, which is not a column of {sheet.EntityType.Name} or of one of its parents.");
            }
        }
    }

    private static bool IsNumber(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(byte) || type == typeof(short) || type == typeof(int) || type == typeof(long) || type == typeof(float) || type == typeof(double) || type == typeof(decimal);
    }

    /// <summary>The reports a page places with <see cref="PageReportAttribute"/>.</summary>
    private static List<PageMetadata> CompilePageReports(List<PageMetadata> pages, IReadOnlyList<ReportMetadata> reports, List<MetadataError> errors)
    {
        var byType = reports.ToDictionary(r => r.ClrType);
        return [.. pages.Select(page =>
        {
            var attributes = page.ClrType.GetCustomAttributes<PageReportAttribute>().ToList();
            if (attributes.Count == 0) return page;
            var placed = new List<PageReportMetadata>();
            foreach (var attribute in attributes)
            {
                void Fail(string why) => errors.Add(new(MetadataErrorCodes.InvalidPageReport, $"[PageReport(typeof({attribute.ReportType.Name}))] on {page.ClrType.Name} {why}", page.Name));
                if (!byType.TryGetValue(attribute.ReportType, out var report))
                    Fail("is not an installed report.");
                else if (page.Kind is not (PageKind.List or PageKind.Card or PageKind.ListPart))
                    Fail("is on a page that is not a list or a card.");
                else if (report.Items.Count == 0 || report.Items[0].Table != page.Table)
                    Fail($"needs {page.Table.ClrType.Name} as the first item of the report's dataset: the row or the selection filters it.");
                else
                    placed.Add(new PageReportMetadata(report, attribute.Area, attribute.Promoted, attribute.Icon ?? Icon.Printer, attribute.Caption, page.ClrType));
            }
            return page with { Reports = placed };
        })];
    }
}
