using System.Globalization;
using System.Reflection;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Security;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Planning;

/// <summary>A calendar appointment: the row, its start and end as instants (UTC), whether it spans whole days, and its resource.</summary>
public sealed record CalendarItem(TableEntity Entity, DateTimeOffset Start, DateTimeOffset End, bool AllDay, string? Resource);

/// <summary>A calendar resource (a lane): its value as text and its name.</summary>
public sealed record CalendarResource(string Id, string Title);

/// <summary>What a calendar renders for a period: appointments, resources and whether there were more rows than fit.</summary>
public sealed record CalendarData(IReadOnlyList<CalendarItem> Items, IReadOnlyList<CalendarResource> Resources, int Total, bool Truncated);

/// <summary>A kanban column: its value, name, color, limit and cards (the first ones, if there are more).</summary>
public sealed record KanbanColumn(string Id, object Value, string Caption, FieldStyle Style, int? Limit, IReadOnlyList<TableEntity> Cards, int Total);

/// <summary>A Gantt task: the row, its id (the key as text), its parent, dates and progress (0 to 1).</summary>
public sealed record GanttTask(TableEntity Entity, string Id, string? ParentId, DateTimeOffset Start, DateTimeOffset End, double Progress);

/// <summary>A Gantt dependency: the row of the link table and the tasks it connects.</summary>
public sealed record GanttLinkRow(TableEntity Entity, string From, string To);

/// <summary>What a Gantt renders: tasks, dependencies, whether there were more rows, and what the user can do with dependencies.</summary>
public sealed record GanttData(IReadOnlyList<GanttTask> Tasks, IReadOnlyList<GanttLinkRow> Links, int Total, bool Truncated, bool CanCreateLinks, bool CanDeleteLinks);

/// <summary>
/// Calendar, kanban and Gantt: reads rows with the table's permissions, like a list, and applies the user's drag changes
/// as if made on the card: each field goes through its validation (rules, change reactions and the <c>OnAfterValidate</c>
/// subscribers) and the row is saved with the version read and the page rules. If anything rejects it, the exception
/// reaches the view, which shows the error and reloads.
/// </summary>
public sealed class PlanningService(TableService tables, EventDispatcher events, IMetadataModelProvider models, IPermissions? permissions = null)
{
    private readonly IPermissions _permissions = permissions ?? AllowAllPermissions.Instance;

    /// <summary>The page's fixed filters as list filters.</summary>
    public static IReadOnlyList<ListFilter> Filters(PlanningCommon common)
        => [.. common.Filters.Select(f => new ListFilter(f.Property.Name, Enum.Parse<ListOperator>(f.Operator.ToString()), f.Value, f.ValueEnd))];

    private static IReadOnlyList<ListSort> Sort(PageMetadata page, params ListSort[] first)
        => [.. first, .. page.Layout.OrderBy is { } orderBy ? [new ListSort(orderBy.Name, page.Layout.OrderDescending)] : Array.Empty<ListSort>()];

    // ---- Calendar ----

    /// <summary>The appointments starting between <paramref name="from"/> and <paramref name="to"/> (inclusive) and the resources.</summary>
    public async Task<CalendarData> CalendarAsync(PageMetadata page, DateOnly from, DateOnly to, IReadOnlyList<ListFilter>? extraFilters = null, CancellationToken cancellationToken = default)
    {
        var calendar = page.Layout.Calendar ?? throw new ArgumentException($"{page.Name} is not a calendar page.", nameof(page));
        var table = page.Table;
        var start = table.Field(calendar.Start);
        var range = Bare(start.ClrType) switch
        {
            var t when t == typeof(DateOnly) => new ListFilter(start.Key, ListOperator.Between, from, to),
            var t when t == typeof(DateTime) => new ListFilter(start.Key, ListOperator.Between, from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), to.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc)),
            _ => new ListFilter(start.Key, ListOperator.Between, new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), new DateTimeOffset(to.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero)),
        };
        var rows = await tables.ListAsync(table, new ListQuery
        {
            Filters = [range, .. Filters(calendar.Common), .. extraFilters ?? []],
            Sort = Sort(page, calendar.StartTime is { } time ? [new ListSort(start.Key), new ListSort(table.Field(time).Key)] : [new ListSort(start.Key)]),
            Take = calendar.Common.MaxRows,
        }, count: true, cancellationToken);
        var resource = calendar.Resource is { } resourceProperty ? table.Field(resourceProperty) : null;
        var items = rows.Items.Select(e => ToItem(calendar, table, resource, e)).OfType<CalendarItem>().ToList();
        var resources = resource is null ? [] : await ResourcesAsync(resource, items, cancellationToken);
        return new CalendarData(items, resources, rows.Total, rows.Total > rows.Items.Count);
    }

    /// <summary>A row's start, end and resource; null if it has no start.</summary>
    public static CalendarItem? ToItem(CalendarLayout calendar, TableMetadata table, FieldMetadata? resource, TableEntity entity)
    {
        var startValue = table.Field(calendar.Start).GetValue(entity);
        if (startValue is null) return null;
        var allDay = startValue is DateOnly && calendar.StartTime is null;
        var start = Instant(startValue, calendar.StartTime is { } time ? table.Field(time).GetValue(entity) as TimeOnly? : null);
        DateTimeOffset end;
        if (calendar.Duration is { } duration && table.Field(duration).GetValue(entity) is int minutes && minutes > 0)
            end = start.AddMinutes(minutes);
        else if (calendar.End is { } endProperty && table.Field(endProperty).GetValue(entity) is { } endValue)
            end = endValue switch
            {
                TimeOnly endTime => new DateTimeOffset(DateOnly.FromDateTime(start.UtcDateTime).ToDateTime(endTime), TimeSpan.Zero),
                DateOnly endDate => Instant(endDate, null).AddDays(1),   // a whole day: the calendar end is exclusive
                _ => Instant(endValue, null),
            };
        else
            end = allDay ? start.AddDays(1) : start.AddMinutes(calendar.SlotMinutes);
        if (end <= start) end = allDay ? start.AddDays(1) : start.AddMinutes(calendar.SlotMinutes);
        var resourceId = resource?.GetValue(entity) is { } value ? KeyText(value) : null;
        return new CalendarItem(entity, start, end, allDay, resourceId);
    }

    /// <summary>
    /// Moves or resizes an appointment: the start, end (or duration) and resource fields get the new values (in UTC) with
    /// their validation, and the row is saved. With <paramref name="title"/>, also the title if it is editable text (the
    /// calendar editor allows changing it). Returns the saved row.
    /// </summary>
    public Task<TableRecord> MoveAsync(PageMetadata page, Guid systemId, DateTimeOffset start, DateTimeOffset end, string? resourceId, string? title = null, CancellationToken cancellationToken = default)
    {
        var calendar = page.Layout.Calendar ?? throw new ArgumentException($"{page.Name} is not a calendar page.", nameof(page));
        if (!calendar.Common.Editable) throw new PlatformException(T("This calendar is read-only."));
        var table = page.Table;
        start = start.ToUniversalTime();
        end = end.ToUniversalTime();
        var changes = new List<(FieldMetadata, object?)>();
        var startField = table.Field(calendar.Start);
        if (calendar.StartTime is { } timeProperty)
        {
            changes.Add((startField, DateOnly.FromDateTime(start.UtcDateTime)));
            changes.Add((table.Field(timeProperty), TimeOnly.FromDateTime(start.UtcDateTime)));
        }
        else
        {
            changes.Add((startField, FromInstant(start, startField.ClrType, endOfRange: false)));
        }
        if (calendar.Duration is { } duration)
            changes.Add((table.Field(duration), (int)Math.Round((end - start).TotalMinutes)));
        else if (calendar.End is { } endProperty)
        {
            var endField = table.Field(endProperty);
            changes.Add((endField, Bare(endField.ClrType) == typeof(TimeOnly) ? TimeOnly.FromDateTime(end.UtcDateTime) : FromInstant(end, endField.ClrType, endOfRange: true)));
        }
        if (calendar.Resource is { } resourceProperty && resourceId is not null)
        {
            var resource = table.Field(resourceProperty);
            changes.Add((resource, Parse(resourceId, resource)));
        }
        if (title is not null && table.Field(calendar.Common.Title) is { IsCalculated: false } titleField && titleField.ClrType == typeof(string))
            changes.Add((titleField, title));
        return ChangeAsync(page, systemId, changes, cancellationToken);
    }

    /// <summary>Deletes a row from the calendar or board (with <c>OnDelete</c> and the delete permission).</summary>
    public async Task DeleteAsync(PageMetadata page, Guid systemId, CancellationToken cancellationToken = default)
    {
        _permissions.RequireRun(page.ClrType);
        if (page.Layout.Planning is { Editable: false }) throw new PlatformException(T("This page is read-only."));
        await tables.DeleteAsync(page.Table, [systemId], cancellationToken);
    }

    /// <summary>
    /// Defaults for a new appointment from a calendar slot: the start (day and time, if separate) and the resource, as
    /// equality filters the new card applies to the row.
    /// </summary>
    public static IReadOnlyList<ListFilter> NewDefaults(PageMetadata page, DateTimeOffset? start, string? resourceId)
    {
        var calendar = page.Layout.Calendar ?? throw new ArgumentException($"{page.Name} is not a calendar page.", nameof(page));
        var table = page.Table;
        var defaults = new List<ListFilter>();
        if (start is { } instant)
        {
            instant = instant.ToUniversalTime();
            var startField = table.Field(calendar.Start);
            if (calendar.StartTime is { } time)
            {
                defaults.Add(new ListFilter(startField.Key, ListOperator.Equals, DateOnly.FromDateTime(instant.UtcDateTime)));
                defaults.Add(new ListFilter(table.Field(time).Key, ListOperator.Equals, TimeOnly.FromDateTime(instant.UtcDateTime)));
            }
            else
            {
                defaults.Add(new ListFilter(startField.Key, ListOperator.Equals, FromInstant(instant, startField.ClrType, endOfRange: false)));
            }
        }
        if (calendar.Resource is { } resourceProperty && !string.IsNullOrEmpty(resourceId))
        {
            var resource = table.Field(resourceProperty);
            defaults.Add(new ListFilter(resource.Key, ListOperator.Equals, Parse(resourceId, resource)));
        }
        return defaults;
    }

    /// <summary>
    /// The resources: the rows of the related table (with its name field) if readable, an enum's values, or otherwise the
    /// values found on the appointments.
    /// </summary>
    private async Task<IReadOnlyList<CalendarResource>> ResourcesAsync(FieldMetadata resource, IReadOnlyList<CalendarItem> items, CancellationToken cancellationToken)
    {
        if (resource.Enum is { } values)
            return [.. values.Selectable.Select(v => new CalendarResource(KeyText(v.Value), v.Caption))];
        if (resource.Relation is { } relation && _permissions.Can(relation.Table.ClrType, TablePermission.Read))
        {
            var rows = await tables.ListAsync(relation.Table, new ListQuery { Sort = [new ListSort(relation.Field.Key)], Take = PlanningDefaults.MaxRows }, count: false, cancellationToken);
            return [.. rows.Items.Where(r => relation.Field.GetValue(r) is not null).Select(r => new CalendarResource(
                KeyText(relation.Field.GetValue(r)!),
                relation.DisplayField?.GetValue(r) is { } name && Text(name) is { Length: > 0 } text ? text : KeyText(relation.Field.GetValue(r)!)))];
        }
        return [.. items.Select(i => i.Resource).OfType<string>().Distinct().Order().Select(id => new CalendarResource(id, id))];
    }

    // ---- Kanban ----

    /// <summary>The columns, each with its first cards (by the order field, if any, and the page order).</summary>
    public async Task<IReadOnlyList<KanbanColumn>> KanbanAsync(PageMetadata page, IReadOnlyList<ListFilter>? extraFilters = null, CancellationToken cancellationToken = default)
    {
        var kanban = page.Layout.Kanban ?? throw new ArgumentException($"{page.Name} is not a kanban page.", nameof(page));
        var table = page.Table;
        var column = table.Field(kanban.Column);
        var order = kanban.Order is { } orderProperty ? table.Field(orderProperty) : null;
        var columns = new List<KanbanColumn>();
        foreach (var (value, caption, style) in await ColumnValuesAsync(kanban, column, cancellationToken))
        {
            var rows = await tables.ListAsync(table, new ListQuery
            {
                Filters = [new ListFilter(column.Key, ListOperator.Equals, value), .. Filters(kanban.Common), .. extraFilters ?? []],
                Sort = Sort(page, order is null ? [] : [new ListSort(order.Key)]),
                Take = kanban.Common.MaxRows,
            }, count: true, cancellationToken);
            columns.Add(new KanbanColumn(KeyText(value), value, caption, style, LimitOf(kanban, value), rows.Items, rows.Total));
        }
        return columns;
    }

    /// <summary>
    /// Drops a card: if it changes column, the column field is validated and saved (a full column rejects it); with an
    /// order field, the target column's cards are renumbered (10, 20…) in their resulting order.
    /// </summary>
    public async Task MoveCardAsync(PageMetadata page, Guid systemId, object columnValue, IReadOnlyList<Guid> columnOrder, CancellationToken cancellationToken = default)
    {
        var kanban = page.Layout.Kanban ?? throw new ArgumentException($"{page.Name} is not a kanban page.", nameof(page));
        if (!kanban.Common.Editable) throw new PlatformException(T("This board is read-only."));
        var table = page.Table;
        var column = table.Field(kanban.Column);
        var record = await tables.FindAsync(table, systemId, cancellationToken) ?? throw new PlatformException(T("The card no longer exists; refresh the board."));
        if (!Equals(column.GetValue(record.Entity), columnValue))
        {
            if (LimitOf(kanban, columnValue) is { } limit)
            {
                var count = (await tables.ListAsync(table, new ListQuery { Filters = [new ListFilter(column.Key, ListOperator.Equals, columnValue), .. Filters(kanban.Common)], Take = 0 }, count: true, cancellationToken)).Total;
                if (count >= limit)
                    throw new PlatformException(T("The column {0} is full: it allows {1} cards.", ColumnCaption(column, columnValue), limit));
            }
            await ChangeAsync(page, systemId, [(column, columnValue)], cancellationToken);
        }
        if (kanban.Order is { } orderProperty)
        {
            var order = table.Field(orderProperty);
            for (var i = 0; i < columnOrder.Count; i++)
            {
                var position = (i + 1) * 10;
                var row = await tables.FindAsync(table, columnOrder[i], cancellationToken);
                if (row is null || Equals(order.GetValue(row.Entity), position)) continue;
                await ChangeAsync(page, columnOrder[i], [(order, position)], cancellationToken);
            }
        }
    }

    private static int? LimitOf(KanbanLayout kanban, object value)
        => kanban.Limits.FirstOrDefault(l => Equals(l.Key, value) || KeyText(l.Key) == KeyText(value)) is { Value: > 0 } limit ? limit.Value : null;

    private async Task<IReadOnlyList<(object Value, string Caption, FieldStyle Style)>> ColumnValuesAsync(KanbanLayout kanban, FieldMetadata column, CancellationToken cancellationToken)
    {
        // The enum's values in the environment: an ExtensibleEnum also gets a column for each value added by installed
        // extensions, unless the page declares its columns.
        if (column.Enum is { } enumeration)
        {
            var values = kanban.Columns.Count > 0 ? kanban.Columns : enumeration.Selectable.Select(v => v.Value);
            return [.. values.Select(v => (v, enumeration.CaptionOf(v), enumeration.StyleOf(v)))];
        }
        var relation = column.Relation ?? throw new InvalidOperationException($"{column.Name} has no relation.");
        if (!_permissions.Can(relation.Table.ClrType, TablePermission.Read))
            return [.. kanban.Columns.Select(v => (v, KeyText(v), FieldStyle.Standard))];
        var rows = await tables.ListAsync(relation.Table, new ListQuery
        {
            Filters = kanban.Columns.Count > 0 ? [TableQuery.AnyOf(relation.Field, kanban.Columns)] : [],
            Sort = [new ListSort(relation.Field.Key)],
            Take = 50,
        }, count: false, cancellationToken);
        var found = rows.Items.Where(r => relation.Field.GetValue(r) is not null)
            .Select(r => (Value: relation.Field.GetValue(r)!, Caption: relation.DisplayField?.GetValue(r) is { } name ? Text(name) ?? KeyText(relation.Field.GetValue(r)!) : KeyText(relation.Field.GetValue(r)!), Style: FieldStyle.Standard))
            .ToList();
        // With declared columns, in the declared order.
        return kanban.Columns.Count > 0
            ? [.. kanban.Columns.Select(v => found.FirstOrDefault(f => KeyText(f.Value) == KeyText(v))).Where(f => f.Value is not null)]
            : found;
    }

    private static string ColumnCaption(FieldMetadata column, object value) => column.Enum is { } values ? values.CaptionOf(value) : KeyText(value);

    // ---- Gantt ----

    /// <summary>The tasks with dates (the first ones, in page order) and the dependencies between them.</summary>
    public async Task<GanttData> GanttAsync(PageMetadata page, IReadOnlyList<ListFilter>? extraFilters = null, CancellationToken cancellationToken = default)
    {
        var gantt = page.Layout.Gantt ?? throw new ArgumentException($"{page.Name} is not a Gantt page.", nameof(page));
        var table = page.Table;
        var rows = await tables.ListAsync(table, new ListQuery
        {
            Filters = [.. Filters(gantt.Common), .. extraFilters ?? []],
            Sort = Sort(page),
            Take = gantt.Common.MaxRows,
        }, count: true, cancellationToken);
        var key = MetadataCompiler.GanttKey(table, gantt);
        var tasks = rows.Items.Select(e => ToTask(gantt, table, key, e)).OfType<GanttTask>().ToList();
        var ids = tasks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        // A parent not among the tasks read (filtered out or without dates) leaves the task at the root.
        tasks = [.. tasks.Select(t => t.ParentId is { } parent && !ids.Contains(parent) ? t with { ParentId = null } : t)];

        var links = new List<GanttLinkRow>();
        var canCreate = false;
        var canDelete = false;
        if (gantt.Links is { } layout && LinkTable(page) is { } linkTable && key is not null && tasks.Count > 0 && _permissions.Can(linkTable.ClrType, TablePermission.Read))
        {
            var from = linkTable.Field(layout.From);
            var to = linkTable.Field(layout.To);
            var keys = tasks.Select(t => key.GetValue(t.Entity)).OfType<object>().ToList();
            var linkRows = await tables.ListAsync(linkTable, new ListQuery { Filters = [TableQuery.AnyOf(from, keys)], Take = gantt.Common.MaxRows * 10 }, count: false, cancellationToken);
            foreach (var row in linkRows.Items)
            {
                if (from.GetValue(row) is not { } source || to.GetValue(row) is not { } target) continue;
                var (fromId, toId) = (KeyText(source), KeyText(target));
                if (ids.Contains(fromId) && ids.Contains(toId)) links.Add(new GanttLinkRow(row, fromId, toId));
            }
            canCreate = gantt.CreateLinks && _permissions.Can(linkTable.ClrType, TablePermission.Insert);
            canDelete = gantt.DeleteLinks && _permissions.Can(linkTable.ClrType, TablePermission.Delete);
        }
        return new GanttData(tasks, links, rows.Total, rows.Total > rows.Items.Count, canCreate, canDelete);
    }

    /// <summary>
    /// A row as a task: without start or end it is not rendered; with only one it is a milestone. An end
    /// <see cref="DateOnly"/> covers the whole day (the bar ends when the next day starts).
    /// </summary>
    public static GanttTask? ToTask(GanttLayout gantt, TableMetadata table, FieldMetadata? key, TableEntity entity)
    {
        var startValue = table.Field(gantt.Start).GetValue(entity);
        var endValue = table.Field(gantt.End).GetValue(entity);
        if (startValue is null && endValue is null) return null;
        var start = Instant(startValue ?? endValue!, null);
        var end = endValue is null ? start : Instant(endValue, null);
        if (endValue is DateOnly) end = end.AddDays(1);
        if (startValue is null && endValue is DateOnly) start = end.AddDays(-1);
        if (end < start) end = start;
        var progress = gantt.Progress is { } progressProperty && table.Field(progressProperty).GetValue(entity) is { } value
            ? Math.Clamp(Convert.ToDouble(value, CultureInfo.InvariantCulture) / 100d, 0, 1)
            : 0;
        var id = key?.GetValue(entity) is { } keyValue ? KeyText(keyValue) : entity.SystemId.ToString("N");
        var parent = gantt.Parent is { } parentProperty && table.Field(parentProperty).GetValue(entity) is { } parentValue ? KeyText(parentValue) : null;
        return new GanttTask(entity, id, parent == id ? null : parent, start, end, progress);
    }

    /// <summary>Moves, resizes or changes the progress of a bar: the dates (and progress, if changed) with their validation.</summary>
    public Task<TableRecord> ChangeTaskAsync(PageMetadata page, Guid systemId, DateTimeOffset start, DateTimeOffset end, double? progress, CancellationToken cancellationToken = default)
    {
        var gantt = page.Layout.Gantt ?? throw new ArgumentException($"{page.Name} is not a Gantt page.", nameof(page));
        if (!gantt.Common.Editable) throw new PlatformException(T("This Gantt chart is read-only."));
        var table = page.Table;
        var startField = table.Field(gantt.Start);
        var endField = table.Field(gantt.End);
        var changes = new List<(FieldMetadata, object?)>
        {
            (startField, FromInstant(start.ToUniversalTime(), startField.ClrType, endOfRange: false)),
            (endField, FromInstant(end.ToUniversalTime(), endField.ClrType, endOfRange: true)),
        };
        if (progress is { } share && gantt.Progress is { } progressProperty)
        {
            var field = table.Field(progressProperty);
            changes.Add((field, Convert.ChangeType(Math.Round(Math.Clamp(share, 0, 1) * 100), Bare(field.ClrType), CultureInfo.InvariantCulture)));
        }
        return ChangeAsync(page, systemId, changes, cancellationToken);
    }

    /// <summary>The Gantt's dependency table, or null.</summary>
    public TableMetadata? LinkTable(PageMetadata page)
        => page.Layout.Gantt?.Links is { } links ? models.Current.FindTable(links.LinkTable) : null;

    /// <summary>Creates the dependency between two tasks (a row in the link table, with its <c>OnInsert</c> and the insert permission).</summary>
    public async Task<TableEntity> AddDependencyAsync(PageMetadata page, TableEntity from, TableEntity to, CancellationToken cancellationToken = default)
    {
        var gantt = page.Layout.Gantt ?? throw new ArgumentException($"{page.Name} is not a Gantt page.", nameof(page));
        if (!gantt.CreateLinks) throw new PlatformException(T("This Gantt chart does not allow creating dependencies."));
        var layout = gantt.Links!;
        var linkTable = LinkTable(page) ?? throw new InvalidOperationException($"{layout.LinkTable.Name} is not an installed table.");
        var key = MetadataCompiler.GanttKey(page.Table, gantt)!;
        var entity = EntityTools.New(linkTable);
        linkTable.Field(layout.From).SetValue(entity, key.GetValue(from));
        linkTable.Field(layout.To).SetValue(entity, key.GetValue(to));
        return (await tables.SaveAsync(linkTable, entity, null, cancellationToken)).Entity;
    }

    /// <summary>Deletes a dependency (with <c>OnDelete</c> and the delete permission).</summary>
    public async Task RemoveDependencyAsync(PageMetadata page, Guid linkSystemId, CancellationToken cancellationToken = default)
    {
        var gantt = page.Layout.Gantt ?? throw new ArgumentException($"{page.Name} is not a Gantt page.", nameof(page));
        if (!gantt.DeleteLinks) throw new PlatformException(T("This Gantt chart does not allow deleting dependencies."));
        var linkTable = LinkTable(page) ?? throw new InvalidOperationException($"{page.Name} has no dependency table.");
        await tables.DeleteAsync(linkTable, [linkSystemId], cancellationToken);
    }

    // ---- Shared ----

    /// <summary>
    /// Changes a row's fields as the card would: reads it with its version, validates each changed field (in order) and
    /// saves it with the page rules. A failing validation leaves the row unchanged and reaches the caller.
    /// </summary>
    public async Task<TableRecord> ChangeAsync(PageMetadata page, Guid systemId, IReadOnlyList<(FieldMetadata Field, object? Value)> changes, CancellationToken cancellationToken = default)
    {
        _permissions.RequireRun(page.ClrType);
        var record = await tables.FindAsync(page.Table, systemId, cancellationToken) ?? throw new PlatformException(T("The row no longer exists; refresh the page."));
        var changed = false;
        foreach (var (field, value) in changes)
        {
            if (Equals(field.GetValue(record.Entity), value)) continue;
            await events.ValidateAsync(record.Entity, field, value, cancellationToken: cancellationToken);
            changed = true;
        }
        return changed ? await tables.SaveAsync(page, record.Entity, record.Version, cancellationToken) : record;
    }

    private static Type Bare(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    /// <summary>A date value as a UTC instant (a day at 00:00; with a separate time, at that time).</summary>
    private static DateTimeOffset Instant(object value, TimeOnly? time) => value switch
    {
        DateOnly date => new DateTimeOffset(date.ToDateTime(time ?? TimeOnly.MinValue), TimeSpan.Zero),
        DateTime dateTime => new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc)),
        DateTimeOffset offset => offset.ToUniversalTime(),
        _ => throw new InvalidOperationException($"'{value}' is not a date."),
    };

    /// <summary>
    /// An instant in the field's type. A day as end (<paramref name="endOfRange"/>) is the last day covered: the instant is
    /// exclusive, so midnight counts as the previous day.
    /// </summary>
    private static object FromInstant(DateTimeOffset value, Type type, bool endOfRange) => Bare(type) switch
    {
        var t when t == typeof(DateOnly) => DateOnly.FromDateTime((endOfRange ? value.AddTicks(-1) : value).UtcDateTime),
        var t when t == typeof(DateTime) => value.UtcDateTime,
        _ => value,
    };

    /// <summary>The text of a resource or column in the field's type.</summary>
    private static object? Parse(string text, FieldMetadata field)
    {
        var bare = Bare(field.ClrType);
        if (bare == typeof(string)) return text;
        if (field.Enum is { } values) return values.Parse(text);
        if (bare == typeof(Guid)) return Guid.Parse(text);
        return Convert.ChangeType(text, bare, CultureInfo.InvariantCulture);
    }

    /// <summary>The text keys are compared by (the same the <c>In</c> filter uses).</summary>
    public static string KeyText(object value) => value switch
    {
        Enum e => e.ToString(),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static string? Text(object value) => value is IFormattable formattable ? formattable.ToString(null, CultureInfo.CurrentCulture) : value.ToString();

}
