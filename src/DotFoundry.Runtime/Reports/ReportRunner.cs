using System.Globalization;
using System.Text.Json;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Files;
using DotFoundry.Metadata;
using DotFoundry.Reports;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Security;
using DotFoundry.Runtime.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Reports;

/// <summary>Un motor de salida de informes: recibe el dataset ya leído y devuelve el archivo. Los registra <c>AddDotFoundryReporting</c>.</summary>
public interface IReportRenderer
{
    ReportFormat Format { get; }

    /// <summary>Extensión del archivo sin punto (<c>pdf</c>, <c>xlsx</c>).</summary>
    string Extension { get; }

    string ContentType { get; }

    byte[] Render(ReportData data);
}

/// <summary>
/// Ejecuta informes (13/11/2026): comprueba el permiso de ejecutarlo, lee el dataset con los permisos de quien actúa
/// (<see cref="ReportReader"/>), carga las imágenes que pinta y pasa el resultado al motor del formato. El código del informe
/// (columnas calculadas, textos) corre en una ejecución de extensión sobre una unidad de trabajo que se revierte: un informe
/// no escribe. En segundo plano, la petición se guarda en la bandeja (<see cref="ReportInboxEntry"/>) y la ejecuta
/// <see cref="ReportJobs"/> en la cola <c>reports</c> como el usuario que la pidió.
/// </summary>
public sealed class ReportRunner(
    IMetadataModelProvider models,
    TableService tables,
    ICurrentUser user,
    TimeProvider time,
    IDbContextFactory<PlatformDbContext> factory,
    IEnumerable<IReportRenderer> renderers,
    ReportLimits limits,
    IServiceProvider services,
    IPermissions? permissions = null,
    ICompanyContext? company = null,
    EnvironmentAccessor? session = null,
    IFileStorage? files = null) : IReportRunner
{
    /// <summary>Días que una entrada de la bandeja se guarda.</summary>
    public const int InboxDays = 30;

    private readonly IPermissions _permissions = permissions ?? AllowAllPermissions.Instance;

    public bool CanRun(ReportMetadata report) => _permissions.CanRunReport(report.ClrType);

    /// <summary>Los informes que quien actúa puede ejecutar y se buscan (Ctrl+K).</summary>
    public IEnumerable<ReportMetadata> Searchable => models.Current.Reports.Where(r => r.Searchable && CanRun(r));

    /// <summary>¿Hay motor para el formato? (sin <c>AddDotFoundryReporting</c>, no hay ninguno).</summary>
    public bool Supports(ReportFormat format) => renderers.Any(r => r.Format == format);

    public Task<ReportOutput> RenderAsync<TReport>(ReportFormat format, object? options = null, IReadOnlyDictionary<Type, IReadOnlyDictionary<string, string>>? filters = null,
        CancellationToken cancellationToken = default) where TReport : ReportBase
    {
        var report = models.Current.FindReport(typeof(TReport))
            ?? throw new PlatformException(T("{0} is not a report of an installed extension.", typeof(TReport).Name));
        return RenderAsync(report, format, new ReportRequest { Options = options, Filters = filters ?? new Dictionary<Type, IReadOnlyDictionary<string, string>>() }, cancellationToken);
    }

    /// <summary>Genera el informe al momento.</summary>
    public async Task<ReportOutput> RenderAsync(ReportMetadata report, ReportFormat format, ReportRequest request, CancellationToken cancellationToken = default)
    {
        Require(report);
        var renderer = Renderer(format);
        var data = await ReadAsync(report, request, cancellationToken);
        var content = renderer.Render(data);
        return new ReportOutput(ReportValues.FileName(report, data.Now, renderer.Extension), renderer.ContentType, content, data.RowCount);
    }

    /// <summary>Lee el dataset (sin pintarlo): lo que reciben los motores, y lo que miran las pruebas.</summary>
    public async Task<ReportData> ReadAsync(ReportMetadata report, ReportRequest request, CancellationToken cancellationToken = default)
    {
        Require(report);
        var options = OptionsOf(report, request.Options);
        var data = new ReportData(report, options, request, company?.CompanyName, user.DisplayName, time.GetUtcNow());
        await using var unit = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        await using var execution = ExtensionExecution.Begin(unit.Context, services, session?.Current.Services);
        data.Scope = (ReportScope)Activator.CreateInstance(typeof(ReportScope<>).MakeGenericType(options.GetType()),
            options, execution.Data, user, company?.CompanyName, data.Now, (Func<Type, TableEntity?>)(type => data.Current?.SelfOrAncestor(type)?.Entity), cancellationToken)!;
        await new ReportReader(tables, limits).ReadAsync(data, cancellationToken);
        await LoadMediaAsync(data, cancellationToken);
        // Sin CompleteAsync: lo que el código del informe haya cambiado se revierte.
        return data;
    }

    /// <summary>
    /// Deja el informe en la bandeja de quien lo pide y lo encola en segundo plano. Devuelve el número de la entrada. Antes,
    /// borra las entradas de ese usuario de más de <see cref="InboxDays"/> días.
    /// </summary>
    public async Task<int> EnqueueAsync(ReportMetadata report, ReportFormat format, ReportRequest request, CancellationToken cancellationToken = default)
    {
        Require(report);
        Renderer(format);
        var client = services.GetService<IBackgroundJobClient>()
            ?? throw new PlatformException(T("Reports cannot run in the background in this installation (there is no job queue)."));
        OptionsOf(report, request.Options);
        var now = time.GetUtcNow();
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var old = now.AddDays(-InboxDays);
        await context.Set<ReportInboxEntry>().Where(e => e.UserId == user.UserId && e.RequestedAt < old).ExecuteDeleteAsync(cancellationToken);
        var entry = new ReportInboxEntry
        {
            UserCode = user.UserCode,
            UserId = user.UserId,
            Report = report.Name,
            Description = report.Caption,
            Format = format,
            Status = ReportInboxStatus.Queued,
            RequestedAt = now,
            Request = ReportRequestJson.Write(report, request),
            Culture = $"{CultureInfo.CurrentUICulture.Name}|{CultureInfo.CurrentCulture.Name}",
        };
        context.Add(entry);
        await context.SaveChangesAsync(cancellationToken);
        var environment = session?.Current.Name ?? throw new InvalidOperationException("Background reports need an environment session.");
        client.Enqueue<ReportJobs>(jobs => jobs.RunAsync(environment, company == null ? null : company.CompanyName, entry.EntryNo, CancellationToken.None));
        return entry.EntryNo;
    }

    /// <summary>
    /// Ejecuta una entrada de la bandeja (lo llama <see cref="ReportJobs"/> en un ámbito con el usuario que la pidió): la marca
    /// en curso, genera el informe, guarda el archivo y la marca terminada, o fallida con el error.
    /// </summary>
    public async Task RunEntryAsync(int entryNo, CancellationToken cancellationToken = default)
    {
        await using (var context = await factory.CreateDbContextAsync(cancellationToken))
        {
            var entry = await context.Set<ReportInboxEntry>().SingleOrDefaultAsync(e => e.EntryNo == entryNo, cancellationToken);
            if (entry is null || entry.Status is not ReportInboxStatus.Queued and not ReportInboxStatus.Running) return;
            entry.Status = ReportInboxStatus.Running;
            await context.SaveChangesAsync(cancellationToken);
        }
        ReportInboxStatus status;
        string? message = null, fileName = null;
        Guid? file = null;
        var rows = 0;
        try
        {
            var stored = await LoadEntryAsync(entryNo, cancellationToken);
            ReportOutput output;
            // Una exportación de una lista a Excel (20/11/2026) va por la misma bandeja.
            if (stored.Report == Excel.ExcelListService.InboxReport)
                output = await services.GetRequiredService<Excel.ExcelListService>().RenderStoredAsync(stored.Request, cancellationToken);
            else
            {
                var report = models.Current.FindReport(stored.Report)
                    ?? throw new PlatformException(T("Report '{0}' is not installed any more.", stored.Report));
                output = await RenderAsync(report, stored.Format, ReportRequestJson.Read(report, stored.Request), cancellationToken);
            }
            var storage = files ?? throw new InvalidOperationException("Background reports need the file storage.");
            using var content = new MemoryStream(output.Content, writable: false);
            var info = await storage.SaveAsync(output.FileName, output.ContentType, content, typeof(ReportInboxEntry), nameof(ReportInboxEntry.File), cancellationToken);
            (status, file, fileName, rows) = (ReportInboxStatus.Completed, info.Id, output.FileName, output.Rows);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            (status, message) = (ReportInboxStatus.Failed, e is PlatformException ? e.Message : e.GetBaseException().Message);
        }
        await using (var context = await factory.CreateDbContextAsync(CancellationToken.None))
        {
            var entry = await context.Set<ReportInboxEntry>().SingleAsync(e => e.EntryNo == entryNo, CancellationToken.None);
            entry.Status = status;
            entry.Message = message;
            entry.File = file;
            entry.FileName = fileName;
            entry.Rows = rows;
            entry.CompletedAt = time.GetUtcNow();
            await context.SaveChangesAsync(CancellationToken.None);
        }
    }

    private async Task<ReportInboxEntry> LoadEntryAsync(int entryNo, CancellationToken cancellationToken)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        return await context.Set<ReportInboxEntry>().AsNoTracking().SingleAsync(e => e.EntryNo == entryNo, cancellationToken);
    }

    /// <summary>Las opciones del informe: las recibidas (de su clase) o una fila nueva con los valores por defecto.</summary>
    public static object OptionsOf(ReportMetadata report, object? options)
    {
        var type = report.Options?.ClrType ?? typeof(NoReportOptions);
        if (options is null)
            return Activator.CreateInstance(type)!;
        if (!type.IsInstanceOfType(options))
            throw new PlatformException(T("The options of report '{0}' are a {1}, not a {2}.", report.Caption, type.Name, options.GetType().Name));
        return options;
    }

    private void Require(ReportMetadata report)
    {
        if (!CanRun(report))
            throw new PermissionDeniedException(T("You do not have permission to run report '{0}'.", report.Caption));
    }

    private IReportRenderer Renderer(ReportFormat format)
        => renderers.FirstOrDefault(r => r.Format == format)
            ?? throw new PlatformException(T("This installation cannot generate {0} reports.", format));

    /// <summary>Carga los bytes de las imágenes <c>[Media]</c> que pinta el diseño PDF (solo de las filas leídas).</summary>
    private async Task LoadMediaAsync(ReportData data, CancellationToken cancellationToken)
    {
        if (files is null) return;
        var ids = new HashSet<Guid>();
        void Collect(IEnumerable<PdfElement> elements, ReportItemMetadata? level)
        {
            foreach (var element in elements)
            {
                switch (element)
                {
                    case PdfImageElement image when level is not null && ReportData.Resolve(level, image.Field) is { } column:
                        foreach (var row in data.AllRowsOf(level))
                            if (row.ValueOf(column) is Guid id) ids.Add(id);
                        break;
                    case PdfForEachElement each when data.Report.FindItem(each.EntityType) is { } child:
                        Collect(each.Body, child);
                        break;
                }
            }
        }
        Collect(data.Report.Pdf.Body, null);
        foreach (var id in ids)
        {
            try
            {
                await using var stream = await files.OpenReadAsync(id, cancellationToken);
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer, cancellationToken);
                data.AddMedia(id, buffer.ToArray());
            }
            catch (PlatformException)
            {
                // Una imagen que ya no existe sale vacía.
            }
        }
    }
}

/// <summary>La petición de un informe como JSON (para la bandeja y su trabajo): opciones campo a campo, filtros por tabla y filas.</summary>
public static class ReportRequestJson
{
    private sealed record Stored(Dictionary<string, JsonElement>? Options, Dictionary<string, Dictionary<string, string>>? Filters, List<Guid>? Records);

    public static string Write(ReportMetadata report, ReportRequest request)
    {
        Dictionary<string, JsonElement>? options = null;
        if (report.Options is { } table && request.Options is { } values)
            options = table.Fields.Where(f => !f.IsSystem && !f.IsCalculated)
                .ToDictionary(f => f.Key, f => JsonSerializer.SerializeToElement(f.GetValue((TableEntity)values), f.ClrType));
        var filters = report.AllItems.Where(i => request.FiltersOf(i.Table.ClrType).Count > 0)
            .ToDictionary(i => i.Table.ClrType.FullName!, i => request.FiltersOf(i.Table.ClrType).ToDictionary(f => f.Key, f => f.Value));
        return JsonSerializer.Serialize(new Stored(options, filters, request.Records?.ToList()));
    }

    public static ReportRequest Read(ReportMetadata report, string json)
    {
        var stored = JsonSerializer.Deserialize<Stored>(json) ?? new Stored(null, null, null);
        object? options = null;
        if (report.Options is { } table && stored.Options is not null)
        {
            var entity = (TableEntity)Activator.CreateInstance(table.ClrType)!;
            foreach (var (key, value) in stored.Options)
                if (table.FindField(key) is { IsSystem: false, IsCalculated: false } field)
                    field.SetValue(entity, value.Deserialize(field.ClrType));
            options = entity;
        }
        var filters = new Dictionary<Type, IReadOnlyDictionary<string, string>>();
        foreach (var (typeName, fields) in stored.Filters ?? [])
            if (report.AllItems.FirstOrDefault(i => i.Table.ClrType.FullName == typeName) is { } item)
                filters[item.Table.ClrType] = fields;
        return new ReportRequest { Options = options, Filters = filters, Records = stored.Records };
    }
}

/// <summary>
/// Los informes en segundo plano, en la cola <c>reports</c> de Hangfire: abre un ámbito sobre el entorno y la empresa,
/// se identifica como quien lo pidió (<see cref="Security.IUserImpersonation"/>), con su idioma, y ejecuta la entrada.
/// </summary>
public sealed class ReportJobs(EnvironmentRegistry registry, IServiceScopeFactory scopes)
{
    public const string Queue = "reports";

    [Hangfire.Queue(Queue), AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(string environment, string? company, int entryNo, CancellationToken cancellationToken)
    {
        var runtime = registry.Find(environment);
        if (runtime is null) return;
        await using var scope = runtime.CreateScope(scopes, company);
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        ReportInboxEntry? entry;
        await using (var context = await factory.CreateDbContextAsync(cancellationToken))
            entry = await context.Set<ReportInboxEntry>().AsNoTracking().SingleOrDefaultAsync(e => e.EntryNo == entryNo, cancellationToken);
        if (entry is null) return;
        var (culture, uiCulture) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            // El idioma y la región de quien lo pidió («es-ES|es-ES»): textos, fechas y números como en su pantalla.
            if (entry.Culture?.Split('|') is [{ Length: > 0 } language, ..] parts)
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(parts.Length > 1 && parts[1].Length > 0 ? parts[1] : language);
            }
            if (!await scope.ServiceProvider.GetRequiredService<Security.IUserImpersonation>().ImpersonateAsync(entry.UserId, cancellationToken))
            {
                await using var context = await factory.CreateDbContextAsync(cancellationToken);
                var message = T("The user who requested the report does not exist or cannot sign in any more.");
                await context.Set<ReportInboxEntry>().Where(e => e.EntryNo == entryNo).ExecuteUpdateAsync(s => s
                    .SetProperty(e => e.Status, ReportInboxStatus.Failed)
                    .SetProperty(e => e.Message, message), cancellationToken);
                return;
            }
            await scope.ServiceProvider.GetRequiredService<ReportRunner>().RunEntryAsync(entryNo, cancellationToken);
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, uiCulture);
        }
    }
}
