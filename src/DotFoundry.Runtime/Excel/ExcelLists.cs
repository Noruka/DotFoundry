using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Extensions;
using DotFoundry.Files;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Reports;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Reports;
using DotFoundry.Runtime.Security;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Excel;

/// <summary>Límites de Excel en las listas (20/11/2026): cuántas filas se exportan al momento, cuántas se importan y el lote de lectura.</summary>
public sealed record ExcelLimits(int MaxExportRows = 50_000, int MaxImportRows = 10_000, int BatchSize = 1_000);

/// <summary>Qué hace una importación con una fila cuya clave ya existe.</summary>
public enum ExcelImportMode
{
    /// <summary>La fila cuya clave existe se actualiza; el resto se añade.</summary>
    [Caption("Add and update")] AddAndUpdate,
    /// <summary>Todas se añaden; una clave que ya existe es un error de su fila.</summary>
    [Caption("Add only")] AddOnly,
}

/// <summary>Lo que pide «Import from Excel» tras elegir el archivo (la petición de la importación).</summary>
[Table("excel_import_options", Type = TableType.Virtual), Caption("Import from Excel")]
public class ExcelImportOptions : TableEntity
{
    [Field("mode"), Caption("Mode")]
    public ExcelImportMode Mode { get; set; }

    /// <summary>Solo comprueba las filas, como la prueba previa: no escribe nada aunque no haya errores.</summary>
    [Field("validate_only"), Caption("Only check, do not import")]
    public bool ValidateOnly { get; set; }
}

/// <summary>Un error de una fila importada: su número en la hoja, la columna (su cabecera) si es de un campo y el mensaje.</summary>
public sealed record ExcelImportError(int Row, string? Column, string Message);

/// <summary>
/// El resultado de una importación: cuántas filas se añadieron, actualizaron o quedaron igual, los errores y si se escribió.
/// Con errores no se escribe nada (<see cref="Written"/> false) y <see cref="ErrorFile"/> es el mismo libro con una columna
/// «Error» para corregir y volver a subir.
/// </summary>
public sealed record ExcelImportResult(int Added, int Modified, int Unchanged, IReadOnlyList<ExcelImportError> Errors, bool Written)
{
    public ActionFile? ErrorFile { get; init; }
}

/// <summary>Más filas de las que se exportan al momento: la UI ofrece hacerlo en segundo plano.</summary>
public sealed class ExcelExportTooLargeException(int rows, int limit)
    : PlatformException(T("{0} rows are more than the {1} that can be exported at once.", rows.ToString("N0", CultureInfo.CurrentCulture), limit.ToString("N0", CultureInfo.CurrentCulture)))
{
    public int Rows { get; } = rows;
}

/// <summary>
/// Exportar e importar Excel desde las listas (20/11/2026), sin código en
/// la extensión. Exportar lee la vista (filtros, búsqueda, orden y columnas) por lotes con
/// <see cref="TableService"/> y los permisos de quien actúa; por encima de <see cref="ExcelLimits.MaxExportRows"/> va a la
/// bandeja de informes como un trabajo. Importar empareja las columnas por la hoja <c>_dotfoundry</c> (o por cabecera), y pasa
/// cada fila por lo mismo que la ficha (validación de cada campo, <see cref="TableService.SaveAsync(PageMetadata, TableEntity, uint?, CancellationToken)"/>)
/// dentro de una sola transacción: o entran todas o ninguna.
/// </summary>
public sealed class ExcelListService(
    IMetadataModelProvider models,
    TableService tables,
    ICurrentUser user,
    TimeProvider time,
    IServiceProvider services,
    ExcelLimits limits,
    IExcelWorkbook? workbook = null,
    IPermissions? permissions = null,
    EnvironmentAccessor? session = null,
    IDbContextFactory<PlatformDbContext>? factory = null)
{
    /// <summary>El nombre con el que una exportación en segundo plano queda en la bandeja de informes.</summary>
    public const string InboxReport = "@excel";

    private readonly IPermissions _permissions = permissions ?? AllowAllPermissions.Instance;

    /// <summary>Si la instalación genera y lee Excel (<c>AddDotFoundryReporting</c>).</summary>
    public bool Supported => workbook is not null;

    public ExcelLimits Limits => limits;

    /// <summary>Si quien actúa ve «Export to Excel» en la lista.</summary>
    public bool CanExport(PageMetadata page) => Supported && page.ExcelExport && tables.CanRead(page.Table);

    /// <summary>Si quien actúa ve «Import from Excel» en la lista: hace falta poder insertar o modificar.</summary>
    public bool CanImport(PageMetadata page) => Supported && page.ExcelImport && (tables.Can(page.Table, TablePermission.Insert) || tables.Can(page.Table, TablePermission.Modify));

    /// <summary>Las columnas de la lista tal como las declara (sin variables de página ni campos que no se pueden escribir en una celda).</summary>
    public static IReadOnlyList<ExcelColumn> Columns(PageMetadata page)
        => [.. page.Layout.Columns.Select(c => (Layout: c, Field: page.FindField(c.Property)))
            .Where(c => c.Field is not null && Exportable(c.Field))
            .Select(c => new ExcelColumn(c.Field!, c.Layout.Caption is { } caption ? Of(page.ClrType.Assembly, caption) : c.Field!.Caption))];

    /// <summary>Un campo que va a una celda: ni variable de página, ni binario, ni archivo, ni filtro de totales.</summary>
    public static bool Exportable(FieldMetadata field)
        => !field.IsVariable && !field.IsMedia && !field.IsFlowFilter && !field.IsSecret && field.ClrType != typeof(byte[]) && field.ClrType != typeof(JsonDocument);

    /// <summary>
    /// Exporta las filas de <paramref name="query"/> (filtros, búsqueda y orden; sin tramo) con las <paramref name="columns"/>.
    /// Lanza <see cref="ExcelExportTooLargeException"/> si pasan de <see cref="ExcelLimits.MaxExportRows"/>.
    /// </summary>
    public async Task<ExcelFile> ExportAsync(PageMetadata page, IReadOnlyList<ExcelColumn> columns, ListQuery query, CancellationToken cancellationToken = default)
    {
        if (!page.ExcelExport) throw new PlatformException(T("{0} cannot be exported to Excel.", page.Caption));
        return await ExportTableAsync(page.Table, page.Caption, page.Name, columns, query, cancellationToken);
    }

    /// <summary>Exporta filas de una tabla sin pasar por una lista (<see cref="IExcelExport"/>): el título es el nombre de la hoja y del archivo.</summary>
    public async Task<ExcelFile> ExportTableAsync(TableMetadata table, string title, string? pageName, IReadOnlyList<ExcelColumn> columns, ListQuery query, CancellationToken cancellationToken)
    {
        var engine = Engine();
        if (columns.Count == 0) throw new PlatformException(T("There are no columns to export."));
        var rows = new List<TableEntity>();
        var batch = Math.Max(1, limits.BatchSize);
        var first = await tables.ListAsync(table, query with { Skip = 0, Take = batch }, count: true, cancellationToken);
        if (first.Total > limits.MaxExportRows)
            throw new ExcelExportTooLargeException(first.Total, limits.MaxExportRows);
        rows.AddRange(first.Items);
        for (var skip = batch; first.Items.Count == batch && skip < first.Total; skip += batch)
        {
            var next = await tables.ListAsync(table, query with { Skip = skip, Take = batch }, count: false, cancellationToken);
            rows.AddRange(next.Items);
            if (next.Items.Count < batch) break;
        }
        var content = engine.Write(new ExcelSheet(title, table, pageName, columns, rows));
        return new ExcelFile(FileName(title, "xlsx"), engine.ContentType, content, rows.Count);
    }

    /// <summary>
    /// Deja la exportación en la bandeja de informes de quien la pide y la encola en la cola <c>reports</c>, que la genera como
    /// él (sus permisos, su idioma). Devuelve el número de la entrada.
    /// </summary>
    public async Task<int> EnqueueExportAsync(PageMetadata page, IReadOnlyList<ExcelColumn> columns, ListQuery query, CancellationToken cancellationToken = default)
    {
        Engine();
        if (!page.ExcelExport) throw new PlatformException(T("{0} cannot be exported to Excel.", page.Caption));
        var client = services.GetService<IBackgroundJobClient>()
            ?? throw new PlatformException(T("Reports cannot run in the background in this installation (there is no job queue)."));
        var contexts = factory ?? throw new InvalidOperationException("Background exports need the environment database.");
        var environment = session?.Current.Name ?? throw new InvalidOperationException("Background exports need an environment session.");
        var now = time.GetUtcNow();
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var entry = new ReportInboxEntry
        {
            UserCode = user.UserCode,
            UserId = user.UserId,
            Report = InboxReport,
            Description = page.Caption,
            Format = ReportFormat.Excel,
            Status = ReportInboxStatus.Queued,
            RequestedAt = now,
            Request = StoredExport.Write(page, columns, query),
            Culture = $"{CultureInfo.CurrentUICulture.Name}|{CultureInfo.CurrentCulture.Name}",
        };
        context.Add(entry);
        await context.SaveChangesAsync(cancellationToken);
        var company = session.CompanyName;
        client.Enqueue<ReportJobs>(jobs => jobs.RunAsync(environment, company, entry.EntryNo, CancellationToken.None));
        return entry.EntryNo;
    }

    /// <summary>Genera la exportación guardada en una entrada de la bandeja (lo llama <see cref="ReportRunner.RunEntryAsync"/>), sin límite de filas.</summary>
    public async Task<ReportOutput> RenderStoredAsync(string request, CancellationToken cancellationToken = default)
    {
        var stored = JsonSerializer.Deserialize<StoredExport>(request) ?? throw new PlatformException(T("The export request cannot be read."));
        var page = models.Current.FindPage(stored.Page) ?? throw new PlatformException(T("Page '{0}' is not installed any more.", stored.Page));
        var all = Columns(page);
        var columns = stored.Columns.Select(k => all.FirstOrDefault(c => c.Field.Key == k) ?? (page.Table.FindField(k) is { } f && Exportable(f) ? new ExcelColumn(f, f.Caption) : null))
            .OfType<ExcelColumn>().ToList();
        var query = new ListQuery { Filters = [.. stored.Filters.Select(f => f.ToFilter())], Sort = [.. stored.Sort], Search = stored.Search, SearchIn = stored.SearchIn ?? [] };
        var unlimited = new ExcelListService(models, tables, user, time, services, limits with { MaxExportRows = int.MaxValue }, workbook, permissions, session, factory);
        var file = await unlimited.ExportTableAsync(page.Table, page.Caption, page.Name, columns, query, cancellationToken);
        return new ReportOutput(file.FileName, file.ContentType, file.Content, file.Rows);
    }

    /// <summary>
    /// Importa un libro en la lista. <paramref name="defaults"/> son los filtros fijos de la lista (el enlace de una subpágina),
    /// que rellenan las filas nuevas como en «New». Todo en una transacción: con un solo error, o con
    /// <paramref name="validateOnly"/>, no se escribe nada.
    /// </summary>
    public async Task<ExcelImportResult> ImportAsync(PageMetadata page, byte[] content, ExcelImportMode mode, bool validateOnly = false,
        IReadOnlyList<ListFilter>? defaults = null, CancellationToken cancellationToken = default)
    {
        var engine = Engine();
        if (!page.ExcelImport) throw new PlatformException(T("{0} cannot be imported from Excel.", page.Caption));
        var table = page.Table;
        if (!tables.Can(table, TablePermission.Insert) && (mode == ExcelImportMode.AddOnly || !tables.Can(table, TablePermission.Modify)))
            throw new PermissionDeniedException(T("You do not have permission to change {0}.", table.Caption));
        var sheet = engine.Read(content);
        if (sheet.Table is { } source && !string.Equals(source, table.QualifiedName, StringComparison.Ordinal))
            throw new PlatformException(T("This file was exported from another table ({0}), not from {1}.", source, table.Caption));
        if (sheet.Rows.Count > limits.MaxImportRows)
            throw new PlatformException(T("The file has {0} rows; at most {1} can be imported at once. Split it into smaller files.", sheet.Rows.Count, limits.MaxImportRows));

        var columns = Match(page, sheet);
        if (columns.Count == 0)
            throw new PlatformException(T("No column of the file matches a field of {0}. Use a file exported from this list as a template.", page.Caption));
        var keys = table.BusinessKey.Where(k => !k.IsSystem).ToList();
        var byKey = mode == ExcelImportMode.AddAndUpdate && keys.Count > 0 && keys.All(k => columns.Any(c => c.Field == k));

        var errors = new List<ExcelImportError>();
        int added = 0, modified = 0, unchanged = 0;
        var dispatcher = services.GetRequiredService<EventDispatcher>();
        try
        {
            await tables.InTransactionAsync<bool>(async () =>
            {
                var context = TableService.CurrentTransaction!;
                var transaction = context.Database.CurrentTransaction!;
                foreach (var row in sheet.Rows)
                {
                    if (row.Values.All(v => v is null or ""))
                        continue;
                    await transaction.CreateSavepointAsync("dotfoundry_excel_row", cancellationToken);
                    string? column = null;
                    try
                    {
                        // La fila existente por su clave (solo en «Add and update» y con toda la clave en el archivo).
                        TableRecord? existing = null;
                        if (byKey)
                        {
                            var filters = new List<ListFilter>(defaults ?? []);
                            foreach (var key in keys)
                            {
                                var cell = columns.First(c => c.Field == key);
                                column = cell.Caption;
                                filters.Add(new ListFilter(key.Key, ListOperator.Equals, ExcelValues.Convert(row.Values[cell.Index], key)));
                            }
                            column = null;
                            var found = await tables.ListAsync(table, new ListQuery { Filters = filters, Take = 1 }, count: false, cancellationToken);
                            if (found.Items.Count == 1)
                                existing = await tables.FindAsync(table, found.Items[0].SystemId, cancellationToken);
                        }
                        var entity = existing?.Entity ?? (TableEntity)Activator.CreateInstance(table.ClrType)!;
                        if (existing is null)
                            Pages.PartLinks.ApplyDefaults(entity, defaults);
                        var changed = false;
                        // La clave primero (en una fila nueva), luego el resto en el orden de la página, como quien rellena la ficha.
                        foreach (var cell in columns.OrderBy(c => c.Field.IsKey ? 0 : 1))
                        {
                            if (existing is not null && cell.Field.IsKey) continue;
                            if (!cell.Writable) continue;
                            column = cell.Caption;
                            var value = ExcelValues.Convert(row.Values[cell.Index], cell.Field);
                            // Un enumerado extensible obligatorio en una celda vacía conserva su valor (el por defecto en una fila nueva).
                            if (value is null && cell.Field.Enum is { IsExtensible: true } && !ExcelValues.AcceptsNull(cell.Field)) continue;
                            if (Same(cell.Field.GetValue(entity), value)) continue;
                            await dispatcher.ValidateAsync(entity, cell.Field, value, cancellationToken);
                            changed = true;
                        }
                        column = null;
                        if (existing is null)
                        {
                            await tables.SaveAsync(page, entity, null, cancellationToken);
                            added++;
                        }
                        else if (changed)
                        {
                            await tables.SaveAsync(page, entity, existing.Version, cancellationToken);
                            modified++;
                        }
                        else
                        {
                            unchanged++;
                        }
                        await transaction.ReleaseSavepointAsync("dotfoundry_excel_row", cancellationToken);
                    }
                    catch (Exception ex) when (ex is PlatformException or ListQueryException or DbUpdateException or FilterSyntaxException)
                    {
                        await transaction.RollbackToSavepointAsync("dotfoundry_excel_row", cancellationToken);
                        context.ChangeTracker.Clear();
                        var field = ex is FieldValidationException invalid ? columns.FirstOrDefault(c => c.Field.Key == invalid.FieldName || c.Field.Property.Name == invalid.FieldName)?.Caption : null;
                        errors.Add(new ExcelImportError(row.Number, field ?? column, Message(ex)));
                    }
                }
                if (errors.Count > 0 || validateOnly)
                    throw new RollbackImport();
                return true;
            }, cancellationToken);
        }
        catch (RollbackImport)
        {
            var file = errors.Count == 0 ? null
                : new ActionFile(FileName(T("{0} errors", page.Caption), "xlsx"), engine.ContentType,
                    engine.WithErrors(content, errors.GroupBy(e => e.Row).ToDictionary(g => g.Key, g => string.Join(" ", g.Select(e => e.Column is null ? e.Message : $"{e.Column}: {e.Message}")))));
            return new ExcelImportResult(added, modified, unchanged, errors, Written: false) { ErrorFile = file };
        }
        return new ExcelImportResult(added, modified, unchanged, errors, Written: true);
    }

    /// <summary>Una columna del archivo emparejada con un campo de la tabla: su posición, su cabecera y si se escribe.</summary>
    private sealed record MatchedColumn(int Index, string Caption, FieldMetadata Field, bool Writable);

    /// <summary>
    /// Empareja cada columna del archivo con un campo: por la hoja <c>_dotfoundry</c>; si no, por la cabecera (el caption de la
    /// página o del campo, en el idioma del usuario o en el del código) o por el nombre de la propiedad. Lo que no empareja
    /// se ignora. Se escriben los campos que se editan en la lista: ni los calculados, ni los de sistema, ni los de solo lectura.
    /// </summary>
    private static List<MatchedColumn> Match(PageMetadata page, ExcelReadSheet sheet)
    {
        var table = page.Table;
        var layouts = page.Layout.Columns.Where(c => page.FindField(c.Property) is not null).ToDictionary(c => page.FindField(c.Property)!, c => c);
        var matched = new List<MatchedColumn>();
        for (var i = 0; i < sheet.Headers.Count; i++)
        {
            var header = sheet.Headers[i].Trim();
            FieldMetadata? field = i < sheet.Keys.Count && sheet.Keys[i] is { } key ? table.FindField(key) : null;
            field ??= layouts.FirstOrDefault(l => l.Value.Caption is { } caption && (Same(header, Of(page.ClrType.Assembly, caption)) || Same(header, caption))).Key;
            field ??= table.AllFields.FirstOrDefault(f => Same(header, f.Caption) || Same(header, f.SourceCaption) || Same(header, f.Key) || Same(header, f.Property.Name));
            if (field is null || !Exportable(field) || matched.Any(m => m.Field == field)) continue;
            var readOnly = layouts.TryGetValue(field, out var layout) && layout.ReadOnly;
            var writable = !field.IsSystem && !field.IsCalculated && !field.AutoIncrement && !readOnly && field.IsStored;
            matched.Add(new MatchedColumn(i, header, field, writable || (field.IsKey && !field.IsSystem && !field.AutoIncrement)));
        }
        return matched;
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool Same(object? a, object? b) => a is byte[] x && b is byte[] y ? x.AsSpan().SequenceEqual(y) : Equals(a, b);

    private static string Message(Exception ex) => ex switch
    {
        DbUpdateException { InnerException: { } inner } => inner.Message,
        _ => ex.Message,
    };

    private IExcelWorkbook Engine() => workbook ?? throw new PlatformException(T("This installation cannot generate Excel files."));

    private sealed class RollbackImport : Exception;

    /// <summary>Un nombre de archivo con el título y la fecha, sin caracteres que no admita un nombre de archivo.</summary>
    private string FileName(string title, string extension)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string([.. title.Select(c => invalid.Contains(c) ? '_' : c)]).Trim();
        return $"{(name.Length == 0 ? "Export" : name)} {time.GetUtcNow().ToLocalTime():yyyy-MM-dd HHmm}.{extension}";
    }

    /// <summary>Una exportación en segundo plano guardada en la bandeja: la página, sus columnas y la consulta con valores de texto.</summary>
    private sealed record StoredExport(string Page, List<string> Columns, List<StoredFilter> Filters, List<ListSort> Sort, string? Search, List<string>? SearchIn)
    {
        public static string Write(PageMetadata page, IReadOnlyList<ExcelColumn> columns, ListQuery query)
            => JsonSerializer.Serialize(new StoredExport(page.Name, [.. columns.Select(c => c.Field.Key)], [.. query.Filters.Select(StoredFilter.From)], [.. query.Sort], query.Search, [.. query.SearchIn]));
    }

    /// <summary>Un filtro guardado con su valor como texto invariante (o una lista de textos); <c>TableQuery.Convert</c> lo vuelve a su tipo.</summary>
    private sealed record StoredFilter(string Property, ListOperator Operator, JsonElement? Value, JsonElement? ValueEnd)
    {
        public static StoredFilter From(ListFilter filter) => new(filter.Property, filter.Operator, Encode(filter.Value), Encode(filter.ValueEnd));

        public ListFilter ToFilter() => new(Property, Operator, Decode(Value), Decode(ValueEnd));

        private static JsonElement? Encode(object? value) => value switch
        {
            null => null,
            string text => JsonSerializer.SerializeToElement(text),
            IEnumerable list => JsonSerializer.SerializeToElement(list.Cast<object?>().Select(Text).ToArray()),
            _ => JsonSerializer.SerializeToElement(Text(value)),
        };

        private static object? Decode(JsonElement? value) => value switch
        {
            { ValueKind: JsonValueKind.Array } list => list.EnumerateArray().Select(e => e.GetString()).ToArray(),
            { ValueKind: JsonValueKind.String } text => text.GetString(),
            _ => null,
        };

        private static string? Text(object? value) => value switch
        {
            null => null,
            Enum choice => choice.ToString(),
            DateTime at => at.ToString("o", CultureInfo.InvariantCulture),
            DateTimeOffset at => at.UtcDateTime.ToString("o", CultureInfo.InvariantCulture),
            DateOnly day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeOnly hour => hour.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };
    }
}

/// <summary>
/// <see cref="IExcelExport"/> para las extensiones: la lista de la tabla (la primera instalada) da las columnas por defecto
/// y los filtros se escriben con la sintaxis de filtros.
/// </summary>
public sealed class ExcelExport(IMetadataModelProvider models, ExcelListService lists) : IExcelExport
{
    public async Task<ExcelFile> ExportAsync<TEntity>(IReadOnlyDictionary<string, string>? filters = null, IReadOnlyList<string>? columns = null, CancellationToken cancellationToken = default)
        where TEntity : TableEntity
    {
        var model = models.Current;
        var table = model.FindTable(typeof(TEntity)) ?? throw new PlatformException(T("{0} is not a table of an installed extension.", typeof(TEntity).Name));
        var page = model.Pages.FirstOrDefault(p => p.Kind == PageKind.List && p.Table == table);
        var defaults = page is not null ? ExcelListService.Columns(page)
            : [.. table.AllFields.Where(f => !f.IsSystem && ExcelListService.Exportable(f)).Select(f => new ExcelColumn(f, f.Caption))];
        var chosen = columns is null ? defaults
            : [.. columns.Select(k => defaults.FirstOrDefault(c => c.Field.Key == k) ?? (table.FindField(k) is { } f && ExcelListService.Exportable(f) ? new ExcelColumn(f, f.Caption)
                : throw new PlatformException(T("{0} has no field '{1}'.", table.Caption, k))))];
        var query = new ListQuery { Filters = [.. (filters ?? new Dictionary<string, string>()).Select(f => ListFilter.Of(table.Field(f.Key).Key, f.Value))] };
        return await lists.ExportTableAsync(table, page?.Caption ?? table.Caption, page?.Name, chosen, query, cancellationToken);
    }
}
