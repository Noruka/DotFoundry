using System.Reflection;
using DotFoundry.Pages;

namespace DotFoundry.Metadata;

public static partial class MetadataCompiler
{
    /// <summary>
    /// A diagram needs a title that is a table field, a key field (the declared one, or the primary key if it is a
    /// single field) and, if it reads links from another table or a parent field, that table must be installed and the
    /// source and target fields must have the key field's type.
    /// </summary>
    private static void ValidateDiagram(Type type, TableMetadata table, DiagramLayout diagram, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors)
    {
        if (table.FindField(diagram.Title) is null)
            errors.Add(new(MetadataErrorCodes.InvalidDiagram, $"Diagram '{type.Name}' titles its nodes with '{diagram.Title.Name}', which is not a field of {table.ClrType.Name}.", type.FullName));
        foreach (var field in diagram.Fields)
        {
            if (table.FindField(field.Property) is null)
                errors.Add(new(MetadataErrorCodes.InvalidDiagram, $"Diagram '{type.Name}' shows '{field.Property.Name}', which is not a field of {table.ClrType.Name}.", type.FullName));
        }
        foreach (var filter in diagram.Filters)
        {
            if (table.FindField(filter.Property) is null)
                errors.Add(new(MetadataErrorCodes.InvalidDiagram, $"Diagram '{type.Name}' filters by '{filter.Property.Name}', which is not a field of {table.ClrType.Name}.", type.FullName));
        }
        ValidateFilters($"Diagram '{type.Name}'", table, diagram.Filters, errors, type.FullName!);
        foreach (var badge in diagram.Node.Badges)
        {
            if (table.FindField(badge.Property) is null)
                errors.Add(new(MetadataErrorCodes.InvalidDiagram, $"Diagram '{type.Name}' shows the badge '{badge.Property.Name}', which is not a field of {table.ClrType.Name}.", type.FullName));
        }
        if (diagram.Node.Subtitle is { } subtitle && table.FindField(subtitle) is null)
            errors.Add(new(MetadataErrorCodes.InvalidDiagram, $"Diagram '{type.Name}' subtitles its nodes with '{subtitle.Name}', which is not a field of {table.ClrType.Name}.", type.FullName));
        if (diagram.Node.Accent is { } accent && table.FindField(accent) is null)
            errors.Add(new(MetadataErrorCodes.InvalidDiagram, $"Diagram '{type.Name}' colours its nodes by '{accent.Name}', which is not a field of {table.ClrType.Name}.", type.FullName));

        var key = DiagramKey(table, diagram);
        if (key is null)
        {
            errors.Add(new(MetadataErrorCodes.InvalidDiagram, diagram.Key is null
                ? $"Diagram '{type.Name}' needs Key(...): {table.ClrType.Name} has a primary key of {table.BusinessKey.Count()} fields, and the links need a single one."
                : $"Diagram '{type.Name}' uses '{diagram.Key.Name}' as key, which is not a field of {table.ClrType.Name}.", type.FullName));
            return;
        }
        var keyType = FieldControls.Underlying(key.ClrType);

        if (diagram.Parent is { } parent)
        {
            var parentField = table.FindField(parent);
            if (parentField is null)
                errors.Add(new(MetadataErrorCodes.InvalidDiagramLink, $"Diagram '{type.Name}' links by '{parent.Name}', which is not a field of {table.ClrType.Name}.", type.FullName));
            else if (FieldControls.Underlying(parentField.ClrType) != keyType)
                errors.Add(new(MetadataErrorCodes.InvalidDiagramLink, $"Diagram '{type.Name}' links by '{parent.Name}' ({TypeName(parentField.ClrType)}), which must have the type of the key field '{key.Property.Name}' ({TypeName(key.ClrType)}).", type.FullName));
        }

        if (diagram.Links is { } links)
        {
            if (!tables.TryGetValue(links.LinkTable, out var linkTable))
            {
                errors.Add(new(MetadataErrorCodes.InvalidDiagramLink, $"Diagram '{type.Name}' reads its links from {links.LinkTable.Name}, which is not an installed table.", type.FullName));
                return;
            }
            foreach (var (property, role) in new[] { (links.From, "source"), (links.To, "target") })
            {
                var field = linkTable.FindField(property);
                if (field is null)
                    errors.Add(new(MetadataErrorCodes.InvalidDiagramLink, $"Diagram '{type.Name}' takes the {role} of each link from '{property.Name}', which is not a field of {linkTable.ClrType.Name}.", type.FullName));
                else if (FieldControls.Underlying(field.ClrType) != keyType)
                    errors.Add(new(MetadataErrorCodes.InvalidDiagramLink, $"Diagram '{type.Name}' takes the {role} of each link from '{property.Name}' ({TypeName(field.ClrType)}), which must have the type of the key field '{key.Property.Name}' ({TypeName(key.ClrType)}).", type.FullName));
            }
            if (links.Label is { } label && linkTable.FindField(label) is null)
                errors.Add(new(MetadataErrorCodes.InvalidDiagramLink, $"Diagram '{type.Name}' labels each link with '{label.Name}', which is not a field of {linkTable.ClrType.Name}.", type.FullName));
            if (links.Style is { } style && linkTable.FindField(style) is null)
                errors.Add(new(MetadataErrorCodes.InvalidDiagramLink, $"Diagram '{type.Name}' colours each link by '{style.Name}', which is not a field of {linkTable.ClrType.Name}.", type.FullName));
        }
    }

    /// <summary>
    /// Calendar, kanban and Gantt: each declared field exists in the table and has the type the view can read and
    /// write. The shared parts (title, fields, color, filters) are here, with the code of each page type.
    /// </summary>
    private static void ValidatePlanning(Type type, TableMetadata table, PageLayout layout, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors)
    {
        if (layout.Planning is not { } common) return;
        var code = layout.Calendar is not null ? MetadataErrorCodes.InvalidCalendar : layout.Kanban is not null ? MetadataErrorCodes.InvalidKanban : MetadataErrorCodes.InvalidGantt;
        var kind = layout.Calendar is not null ? "Calendar" : layout.Kanban is not null ? "Kanban" : "Gantt";
        void Error(string message) => errors.Add(new(code, $"{kind} '{type.Name}' {message}.", type.FullName));
        FieldMetadata? Field(PropertyInfo? property, string role)
        {
            if (property is null) return null;
            var field = table.FindField(property);
            if (field is null) Error($"takes the {role} from '{property.Name}', which is not a field of {table.ClrType.Name}");
            return field;
        }
        static Type Bare(Type t) => Nullable.GetUnderlyingType(t) ?? t;
        static bool IsInstant(Type t) => Bare(t) == typeof(DateTime) || Bare(t) == typeof(DateTimeOffset);
        static bool IsDate(Type t) => IsInstant(t) || Bare(t) == typeof(DateOnly);
        static bool IsNumber(Type t) => Bare(t) is var b && (b == typeof(int) || b == typeof(long) || b == typeof(decimal) || b == typeof(double) || b == typeof(float) || b == typeof(short));

        Field(common.Title, "title");
        foreach (var field in common.Fields) Field(field.Property, "field");
        Field(common.Color, "colour");
        foreach (var filter in common.Filters) Field(filter.Property, "filter");
        ValidateFilters($"{kind} '{type.Name}'", table, common.Filters, errors, type.FullName!);

        if (layout.Calendar is { } calendar)
        {
            var start = Field(calendar.Start, "start");
            var startTime = Field(calendar.StartTime, "start time");
            var end = Field(calendar.End, "end");
            var duration = Field(calendar.Duration, "duration");
            Field(calendar.Resource, "resource");
            if (start is not null && startTime is null && !IsDate(start.ClrType))
                Error($"starts at '{start.Name}' ({TypeName(start.ClrType)}), which must be a DateTime, DateTimeOffset or DateOnly");
            if (start is not null && startTime is not null && (Bare(start.ClrType) != typeof(DateOnly) || Bare(startTime.ClrType) != typeof(TimeOnly)))
                Error($"starts at '{start.Name}' and '{startTime.Name}', which must be a DateOnly and a TimeOnly");
            if (start is not null && end is not null && !(startTime is not null ? Bare(end.ClrType) == typeof(TimeOnly) : Bare(end.ClrType) == Bare(start.ClrType)))
                Error($"ends at '{end.Name}' ({TypeName(end.ClrType)}), which must have the type of the start{(startTime is not null ? " time (TimeOnly)" : "")}");
            if (duration is not null && Bare(duration.ClrType) != typeof(int))
                Error($"takes the duration from '{duration.Name}', which must be an int (minutes)");
        }
        else if (layout.Kanban is { } kanban)
        {
            var column = Field(kanban.Column, "column");
            if (column is not null && !EnumMetadata.IsEnum(column.ClrType) && column.Relation is null)
                Error($"makes its columns from '{column.Name}', which must be an enum or a field with a simple [TableRelation] (without When)");
            if (column is not null && column.IsCalculated)
                Error($"makes its columns from '{column.Name}', a calculated field that cannot be changed");
            if (column is not null && EnumMetadata.IsEnum(column.ClrType))
                foreach (var value in kanban.Columns.Concat(kanban.Limits.Keys))
                {
                    if (value.GetType() != Bare(column.ClrType))
                        Error($"names the column '{value}', which is not a value of {Bare(column.ClrType).Name}");
                    else if (column.Enum is { IsExtensible: true } values && values.Find(value) is null)
                        errors.Add(new(MetadataErrorCodes.UnknownEnumValue, $"Kanban page '{type.Name}' names the column '{value}', a value of {Bare(column.ClrType).Name} that no installed extension declares.", type.FullName));
                }
            Field(kanban.Subtitle, "subtitle");
            foreach (var badge in kanban.Badges) Field(badge.Property, "badge");
            if (Field(kanban.Order, "order") is { } order && Bare(order.ClrType) != typeof(int))
                Error($"orders its cards by '{order.Name}', which must be an int");
        }
        else if (layout.Gantt is { } gantt)
        {
            var start = Field(gantt.Start, "start");
            var end = Field(gantt.End, "end");
            if (start is not null && !IsDate(start.ClrType))
                Error($"starts at '{start.Name}' ({TypeName(start.ClrType)}), which must be a DateOnly, DateTime or DateTimeOffset");
            if (start is not null && end is not null && Bare(start.ClrType) != Bare(end.ClrType))
                Error($"ends at '{end.Name}' ({TypeName(end.ClrType)}), which must have the type of the start ({TypeName(start.ClrType)})");
            if (Field(gantt.Progress, "progress") is { } progress && !IsNumber(progress.ClrType))
                Error($"takes the progress from '{progress.Name}', which must be a number (a percentage)");
            var key = gantt.Key is { } keyProperty ? Field(keyProperty, "key") : table.BusinessKey.Count() == 1 ? table.BusinessKey.Single() : null;
            if (key is null && (gantt.Parent is not null || gantt.Links is not null))
                Error($"needs Key(...): {table.ClrType.Name} has a primary key of {table.BusinessKey.Count()} fields, and the parent and the dependencies need a single one");
            if (Field(gantt.Parent, "parent") is { } parent && key is not null && Bare(parent.ClrType) != Bare(key.ClrType))
                Error($"takes the parent from '{parent.Name}' ({TypeName(parent.ClrType)}), which must have the type of the key '{key.Name}' ({TypeName(key.ClrType)})");
            if (gantt.Links is { } links)
            {
                if (!tables.TryGetValue(links.LinkTable, out var linkTable))
                    Error($"reads its dependencies from {links.LinkTable.Name}, which is not an installed table");
                else
                    foreach (var (property, role) in new[] { (links.From, "from"), (links.To, "to") })
                    {
                        var field = linkTable.FindField(property);
                        if (field is null)
                            Error($"takes the {role} of each dependency from '{property.Name}', which is not a field of {linkTable.ClrType.Name}");
                        else if (key is not null && Bare(field.ClrType) != Bare(key.ClrType))
                            Error($"takes the {role} of each dependency from '{property.Name}' ({TypeName(field.ClrType)}), which must have the type of the key '{key.Name}' ({TypeName(key.ClrType)})");
                    }
            }
        }
    }

    /// <summary>The field identifying a Gantt task for parent and dependencies: the declared one, or the business key if it is a single field.</summary>
    public static FieldMetadata? GanttKey(TableMetadata table, GanttLayout gantt)
        => gantt.Key is { } key ? table.FindField(key) : table.BusinessKey.Count() == 1 ? table.BusinessKey.Single() : null;

    /// <summary>The field identifying a node in links: the one declared with <c>Key(...)</c>, or the business key if it is a single field.</summary>
    public static FieldMetadata? DiagramKey(TableMetadata table, DiagramLayout diagram)
        => diagram.Key is { } key ? table.FindField(key) : table.BusinessKey.Count() == 1 ? table.BusinessKey.Single() : null;
}
