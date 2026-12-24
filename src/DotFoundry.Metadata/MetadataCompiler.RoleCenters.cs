using System.Reflection;
using DotFoundry.Pages;

namespace DotFoundry.Metadata;

public static partial class MetadataCompiler
{
    private static List<WidgetMetadata> CompileWidgets(List<ExtensionMetadata> extensions, Dictionary<Type, TableMetadata> tablesByType, Dictionary<string, Type> typeNames, List<MetadataError> errors)
    {
        var widgets = new List<WidgetMetadata>();
        foreach (var extension in extensions)
        {
            foreach (var type in WidgetTypes(extension.Assembly))
            {
                if (!RegisterTypeName(type, extension.Assembly, typeNames, errors)) continue;
                var widget = CompileWidget(type, extension, tablesByType, errors);
                if (widget is not null) widgets.Add(widget);
            }
        }
        return widgets;
    }

    private static WidgetMetadata? CompileWidget(Type type, ExtensionMetadata extension, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors)
    {
        Widget widget;
        WidgetLayout layout;
        try
        {
            widget = (Widget)Activator.CreateInstance(type)!;
            layout = widget.BuildLayout();
        }
        catch (Exception e)
        {
            errors.Add(new(MetadataErrorCodes.WidgetWithoutTable, $"Widget '{type.Name}' could not be built: {e.GetBaseException().Message}", type.FullName));
            return null;
        }

        TableMetadata? table = null;
        if (widget.EntityType is { } entityType && !tables.TryGetValue(entityType, out table))
        {
            errors.Add(new(MetadataErrorCodes.WidgetWithoutTable, $"Widget '{type.Name}' is for {entityType.Name}, which is not an installed table.", type.FullName));
            return null;
        }

        if (table is not null)
        {
            ValidateFilters($"Widget '{type.Name}'", table, layout.Filters, errors, type.FullName!);
            if (layout.RateFilters is { } rate)
                ValidateFilters($"Widget '{type.Name}'", table, rate, errors, type.FullName!);
        }
        ValidateWidgetPeriods(type, layout, table, errors);
        return new WidgetMetadata(type, type.FullName!, Caption(type), widget.Kind, table, extension, layout);
    }

    /// <summary>Periods, series, comparisons and value widgets (DF0323–DF0325).</summary>
    private static void ValidateWidgetPeriods(Type type, WidgetLayout layout, TableMetadata? table, List<MetadataError> errors)
    {
        var name = type.FullName!;
        void DateField(PropertyInfo? property, string what)
        {
            if (property is null || table is null) return;
            var field = table.FindField(property);
            var underlying = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (field is null)
                errors.Add(new(MetadataErrorCodes.InvalidDatePeriod, $"Widget '{type.Name}' uses {property.Name} for {what}, which is not a field of {table.Name}.", name));
            else if (underlying != typeof(DateOnly) && underlying != typeof(DateTime) && underlying != typeof(DateTimeOffset))
                errors.Add(new(MetadataErrorCodes.InvalidDatePeriod, $"Widget '{type.Name}' uses {field.Key} for {what}, which is not a date ({underlying.Name}).", name));
        }
        if (layout.GroupPeriod is not null)
            DateField(layout.GroupBy, "its date periods");
        if (layout.Kind == WidgetKind.Cue && layout.Period is not null)
            DateField(layout.PeriodProperty, "its period");
        if (layout.Compare is not null && layout.Period is null)
            errors.Add(new(MetadataErrorCodes.InvalidComparison, $"Widget '{type.Name}' compares with another period but declares no Period.", name));
        if (layout.SeriesBy is { } series)
        {
            if (layout.Chart is ChartKind.Pie or ChartKind.Donut)
                errors.Add(new(MetadataErrorCodes.InvalidComparison, $"Widget '{type.Name}' declares Series on a {layout.Chart} chart, which has a single series.", name));
            else if (table is not null && table.FindField(series) is null)
                errors.Add(new(MetadataErrorCodes.InvalidComparison, $"Widget '{type.Name}' uses {series.Name} for its series, which is not a field of {table.Name}.", name));
        }
        if (layout.Kind == WidgetKind.Value && layout.ValueType is { } valueType
            && valueType != typeof(int) && valueType != typeof(long) && valueType != typeof(decimal) && valueType != typeof(double) && valueType != typeof(TimeSpan))
            errors.Add(new(MetadataErrorCodes.InvalidValueWidget, $"Widget '{type.Name}' returns {valueType.Name}; a value widget returns int, long, decimal, double or TimeSpan.", name));
    }

    /// <summary>The fixed filter-syntax filters (<see cref="FilterOperator.Matches"/>) of a widget, a diagram or a view, checked against their field type (DF0082).</summary>
    private static void ValidateFilters(string owner, TableMetadata table, IEnumerable<WidgetFilter> filters, List<MetadataError> errors, string name)
    {
        foreach (var filter in filters.Where(f => f.Operator == FilterOperator.Matches))
        {
            if (table.FindField(filter.Property) is not { } field)
                continue;
            if (FilterExpression.Validate(filter.Value as string, field.ClrType, field.Enum) is { } problem)
                errors.Add(new(MetadataErrorCodes.InvalidFilter, $"{owner} filters {field.Key} with '{filter.Value}', which is not valid: {problem}", name));
            else if (filter.Value is not string { Length: > 0 })
                errors.Add(new(MetadataErrorCodes.InvalidFilter, $"{owner} filters {field.Key} with an empty filter.", name));
        }
    }

    private static List<RoleCenterMetadata> CompileRoleCenters(List<ExtensionMetadata> extensions, List<WidgetMetadata> widgets, Dictionary<string, Type> typeNames, List<MetadataError> errors)
    {
        var widgetsByType = widgets.ToDictionary(w => w.ClrType);
        var roleCenters = new List<RoleCenterMetadata>();
        foreach (var extension in extensions)
        {
            foreach (var type in RoleCenterTypes(extension.Assembly))
            {
                if (!RegisterTypeName(type, extension.Assembly, typeNames, errors)) continue;
                var roleCenter = CompileRoleCenter(type, extension, widgetsByType, errors);
                if (roleCenter is not null) roleCenters.Add(roleCenter);
            }
        }
        return roleCenters;
    }

    private static RoleCenterMetadata? CompileRoleCenter(Type type, ExtensionMetadata extension, Dictionary<Type, WidgetMetadata> widgets, List<MetadataError> errors)
    {
        RoleCenterLayout layout;
        try
        {
            layout = ((RoleCenter)Activator.CreateInstance(type)!).BuildLayout();
        }
        catch (Exception e)
        {
            errors.Add(new(MetadataErrorCodes.RoleCenterWithoutWidget, $"Role center '{type.Name}' could not be built: {e.GetBaseException().Message}", type.FullName));
            return null;
        }

        var placed = new List<RoleCenterWidget>();
        var seen = new HashSet<Type>();
        // Automatic placement: left to right; what does not fit in the row wraps to the next one.
        var cursorColumn = 1;
        var cursorRow = 1;
        var rowHeight = 0;
        foreach (var placement in layout.Widgets)
        {
            if (!widgets.TryGetValue(placement.WidgetType, out var widget))
            {
                errors.Add(new(MetadataErrorCodes.RoleCenterWithoutWidget, $"Role center '{type.Name}' places {placement.WidgetType.Name}, which is not an installed widget.", type.FullName));
                continue;
            }
            if (!seen.Add(placement.WidgetType))
            {
                errors.Add(new(MetadataErrorCodes.RoleCenterWithoutWidget, $"Role center '{type.Name}' places {placement.WidgetType.Name} twice.", type.FullName));
                continue;
            }
            var columnSpan = Math.Min(placement.ColumnSpan ?? widget.Layout.DefaultColumnSpan, RoleCenterDefaults.Columns);
            var rowSpan = placement.RowSpan ?? widget.Layout.DefaultRowSpan;
            int column, row;
            if (placement.Column is { } fixedColumn && placement.Row is { } fixedRow)
            {
                column = Math.Min(fixedColumn, RoleCenterDefaults.Columns - columnSpan + 1);
                row = fixedRow;
            }
            else
            {
                if (cursorColumn + columnSpan - 1 > RoleCenterDefaults.Columns)
                {
                    cursorColumn = 1;
                    cursorRow += rowHeight;
                    rowHeight = 0;
                }
                column = cursorColumn;
                row = cursorRow;
            }
            // A widget that would cover one placed before it (a pinned widget over an automatic one, or the other way
            // round) moves down until it is clear: overlapping widgets render one behind the other.
            bool Covers(RoleCenterWidget p) =>
                p.Column < column + columnSpan && column < p.Column + p.ColumnSpan && p.Row < row + rowSpan && row < p.Row + p.RowSpan;
            while (placed.Any(Covers))
                row = placed.Where(Covers).Max(p => p.Row + p.RowSpan);
            placed.Add(new RoleCenterWidget(widget, column, row, columnSpan, rowSpan));
            // The cursor continues after the last widget (including a pinned one), like text flow.
            cursorColumn = column + columnSpan;
            cursorRow = row;
            rowHeight = Math.Max(rowHeight, rowSpan);
            if (cursorColumn > RoleCenterDefaults.Columns)
            {
                cursorColumn = 1;
                cursorRow += rowHeight;
                rowHeight = 0;
            }
        }

        return new RoleCenterMetadata(type, type.FullName!, Caption(type), extension, placed, type.GetCustomAttribute<ProfileAttribute>());
    }
}
