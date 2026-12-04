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

/// <summary>Una cita del calendario: la fila, su inicio y fin como instantes (UTC), si ocupa días enteros y su recurso.</summary>
public sealed record CalendarItem(TableEntity Entity, DateTimeOffset Start, DateTimeOffset End, bool AllDay, string? Resource);

/// <summary>Un recurso del calendario (un carril): su valor como texto y su nombre.</summary>
public sealed record CalendarResource(string Id, string Title);

/// <summary>Lo que pinta un calendario en un periodo: citas, recursos y si había más filas de las que caben.</summary>
public sealed record CalendarData(IReadOnlyList<CalendarItem> Items, IReadOnlyList<CalendarResource> Resources, int Total, bool Truncated);

/// <summary>Una columna del kanban: su valor, nombre, color, límite y las tarjetas (las primeras, si hay más).</summary>
public sealed record KanbanColumn(string Id, object Value, string Caption, FieldStyle Style, int? Limit, IReadOnlyList<TableEntity> Cards, int Total);

/// <summary>Una tarea del Gantt: la fila, su identificador (la clave como texto), su padre, fechas y avance (de 0 a 1).</summary>
public sealed record GanttTask(TableEntity Entity, string Id, string? ParentId, DateTimeOffset Start, DateTimeOffset End, double Progress);

/// <summary>Una dependencia del Gantt: la fila de la tabla de enlaces y las tareas que une.</summary>
public sealed record GanttLinkRow(TableEntity Entity, string From, string To);

/// <summary>Lo que pinta un Gantt: tareas, dependencias, si había más filas y qué puede hacer el usuario con las dependencias.</summary>
public sealed record GanttData(IReadOnlyList<GanttTask> Tasks, IReadOnlyList<GanttLinkRow> Links, int Total, bool Truncated, bool CanCreateLinks, bool CanDeleteLinks);

/// <summary>
/// Calendario, kanban y Gantt (punto 5): lee las filas con los permisos de la tabla, como una lista, y aplica los cambios
/// que hace el usuario arrastrando como si los hiciera en la ficha: cada campo pasa por su validación (<c>OnValidate</c> y
/// los suscriptores <c>OnAfterValidate</c>) y la fila se guarda con la versión leída y las reglas de la página. Si algo lo
/// rechaza, la excepción llega a la vista, que enseña el error y vuelve a leer.
/// </summary>
public sealed class PlanningService(TableService tables, EventDispatcher events, IMetadataModelProvider models, IPermissions? permissions = null)
{
    private readonly IPermissions _permissions = permissions ?? AllowAllPermissions.Instance;

    /// <summary>Filtros fijos de la página como filtros de lista.</summary>
    public static IReadOnlyList<ListFilter> Filters(PlanningCommon common)
        => [.. common.Filters.Select(f => new ListFilter(f.Property.Name, Enum.Parse<ListOperator>(f.Operator.ToString()), f.Value, f.ValueEnd))];

    private static IReadOnlyList<ListSort> Sort(PageMetadata page, params ListSort[] first)
        => [.. first, .. page.Layout.OrderBy is { } orderBy ? [new ListSort(orderBy.Name, page.Layout.OrderDescending)] : Array.Empty<ListSort>()];

    // ---- Calendario ----

    /// <summary>Las citas que empiezan entre <paramref name="from"/> y <paramref name="to"/> (incluidos) y los recursos.</summary>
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

    /// <summary>Inicio, fin y recurso de una fila; null si no tiene inicio.</summary>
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
                DateOnly endDate => Instant(endDate, null).AddDays(1),   // un día entero: el fin del calendario es exclusivo
                _ => Instant(endValue, null),
            };
        else
            end = allDay ? start.AddDays(1) : start.AddMinutes(calendar.SlotMinutes);
        if (end <= start) end = allDay ? start.AddDays(1) : start.AddMinutes(calendar.SlotMinutes);
        var resourceId = resource?.GetValue(entity) is { } value ? KeyText(value) : null;
        return new CalendarItem(entity, start, end, allDay, resourceId);
    }

    /// <summary>
    /// Mover o estirar una cita: los campos de inicio, fin (o duración) y recurso reciben los nuevos valores (en UTC) con su
    /// validación, y la fila se guarda. Con <paramref name="title"/>, también el título si es un texto editable (el editor
    /// del calendario lo deja cambiar). Devuelve la fila guardada.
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

    /// <summary>Borra una fila desde el calendario o el tablero (con <c>OnDelete</c> y el permiso de borrar).</summary>
    public async Task DeleteAsync(PageMetadata page, Guid systemId, CancellationToken cancellationToken = default)
    {
        _permissions.RequireRun(page.ClrType);
        if (page.Layout.Planning is { Editable: false }) throw new PlatformException(T("This page is read-only."));
        await tables.DeleteAsync(page.Table, [systemId], cancellationToken);
    }

    /// <summary>
    /// Valores por defecto de una cita nueva desde un hueco del calendario: el inicio (día y hora, si van aparte) y el
    /// recurso, como filtros de igualdad que la ficha nueva pone en la fila.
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
    /// Los recursos: las filas de la tabla relacionada (con su campo de nombre) si se pueden leer, los valores de un
    /// enumerado, o si no los valores que tienen las citas.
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

    /// <summary>Las columnas, cada una con sus primeras tarjetas (por el campo de orden, si lo hay, y el orden de la página).</summary>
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
    /// Soltar una tarjeta: si cambia de columna, el campo de la columna se valida y se guarda (una columna llena la rechaza);
    /// con campo de orden, las tarjetas de la columna de destino se renumeran (10, 20…) en el orden en que quedaron.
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
        // Los valores del enumerado en el entorno: un ExtensibleEnum tiene también una columna por cada valor que añaden las
        // extensiones instaladas (13/11/2026), salvo que la página declare sus columnas.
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
        // Con columnas declaradas, en el orden declarado.
        return kanban.Columns.Count > 0
            ? [.. kanban.Columns.Select(v => found.FirstOrDefault(f => KeyText(f.Value) == KeyText(v))).Where(f => f.Value is not null)]
            : found;
    }

    private static string ColumnCaption(FieldMetadata column, object value) => column.Enum is { } values ? values.CaptionOf(value) : KeyText(value);

    // ---- Gantt ----

    /// <summary>Las tareas con fechas (las primeras, en el orden de la página) y las dependencias entre ellas.</summary>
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
        // Un padre que no está entre las tareas leídas (filtrado o sin fechas) deja a la tarea en la raíz.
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
    /// Una fila como tarea: sin inicio ni fin no se pinta; con uno solo es un hito. Un <see cref="DateOnly"/> de fin cuenta el
    /// día entero (la barra acaba al empezar el día siguiente).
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

    /// <summary>Mover, estirar o cambiar el avance de una barra: las fechas (y el avance, si cambia) con su validación.</summary>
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

    /// <summary>La tabla de dependencias del Gantt, o null.</summary>
    public TableMetadata? LinkTable(PageMetadata page)
        => page.Layout.Gantt?.Links is { } links ? models.Current.FindTable(links.LinkTable) : null;

    /// <summary>Crea la dependencia entre dos tareas (una fila en la tabla de enlaces, con su <c>OnInsert</c> y el permiso de insertar).</summary>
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

    /// <summary>Borra una dependencia (con <c>OnDelete</c> y el permiso de borrar).</summary>
    public async Task RemoveDependencyAsync(PageMetadata page, Guid linkSystemId, CancellationToken cancellationToken = default)
    {
        var gantt = page.Layout.Gantt ?? throw new ArgumentException($"{page.Name} is not a Gantt page.", nameof(page));
        if (!gantt.DeleteLinks) throw new PlatformException(T("This Gantt chart does not allow deleting dependencies."));
        var linkTable = LinkTable(page) ?? throw new InvalidOperationException($"{page.Name} has no dependency table.");
        await tables.DeleteAsync(linkTable, [linkSystemId], cancellationToken);
    }

    // ---- Común ----

    /// <summary>
    /// Cambia campos de una fila como lo haría la ficha: la lee con su versión, valida cada campo que cambia (en orden) y la
    /// guarda con las reglas de la página. Una validación que falla deja la fila como estaba y llega a quien llama.
    /// </summary>
    public async Task<TableRecord> ChangeAsync(PageMetadata page, Guid systemId, IReadOnlyList<(FieldMetadata Field, object? Value)> changes, CancellationToken cancellationToken = default)
    {
        _permissions.RequireRun(page.ClrType);
        var record = await tables.FindAsync(page.Table, systemId, cancellationToken) ?? throw new PlatformException(T("The row no longer exists; refresh the page."));
        var changed = false;
        foreach (var (field, value) in changes)
        {
            if (Equals(field.GetValue(record.Entity), value)) continue;
            await events.ValidateAsync(record.Entity, field, value, cancellationToken);
            changed = true;
        }
        return changed ? await tables.SaveAsync(page, record.Entity, record.Version, cancellationToken) : record;
    }

    private static Type Bare(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    /// <summary>Un valor de fecha como instante UTC (un día, a las 00:00; con hora aparte, a esa hora).</summary>
    private static DateTimeOffset Instant(object value, TimeOnly? time) => value switch
    {
        DateOnly date => new DateTimeOffset(date.ToDateTime(time ?? TimeOnly.MinValue), TimeSpan.Zero),
        DateTime dateTime => new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc)),
        DateTimeOffset offset => offset.ToUniversalTime(),
        _ => throw new InvalidOperationException($"'{value}' is not a date."),
    };

    /// <summary>
    /// Un instante en el tipo del campo. Un día como fin (<paramref name="endOfRange"/>) es el último día que toca: el
    /// instante es exclusivo, así que medianoche cuenta como el día anterior.
    /// </summary>
    private static object FromInstant(DateTimeOffset value, Type type, bool endOfRange) => Bare(type) switch
    {
        var t when t == typeof(DateOnly) => DateOnly.FromDateTime((endOfRange ? value.AddTicks(-1) : value).UtcDateTime),
        var t when t == typeof(DateTime) => value.UtcDateTime,
        _ => value,
    };

    /// <summary>El texto de un recurso o una columna en el tipo del campo.</summary>
    private static object? Parse(string text, FieldMetadata field)
    {
        var bare = Bare(field.ClrType);
        if (bare == typeof(string)) return text;
        if (field.Enum is { } values) return values.Parse(text);
        if (bare == typeof(Guid)) return Guid.Parse(text);
        return Convert.ChangeType(text, bare, CultureInfo.InvariantCulture);
    }

    /// <summary>Texto con el que se comparan las claves (el mismo que usa el filtro <c>In</c>).</summary>
    public static string KeyText(object value) => value switch
    {
        Enum e => e.ToString(),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static string? Text(object value) => value is IFormattable formattable ? formattable.ToString(null, CultureInfo.CurrentCulture) : value.ToString();

}
