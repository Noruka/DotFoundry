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

/// <summary>A report output engine: receives the dataset already read and returns the file. Registered by <c>AddDotFoundryReporting</c>.</summary>
public interface IReportRenderer
{
    ReportFormat Format { get; }

    /// <summary>File extension without the dot (<c>pdf</c>, <c>xlsx</c>).</summary>
    string Extension { get; }

    string ContentType { get; }

    byte[] Render(ReportData data);
}

/// <summary>
/// Runs reports: checks the run permission, reads the dataset with the caller's permissions (<see cref="ReportReader"/>),
/// loads the images it renders and passes the result to the format's engine. Report code (computed columns, texts) runs
/// in an extension execution over a unit of work that is rolled back: a report does not write. In the background, the
/// request is stored in the inbox (<see cref="ReportInboxEntry"/>) and <see cref="ReportJobs"/> runs it on the
/// <c>reports</c> queue as the user who requested it.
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
    /// <summary>Days an inbox entry is kept.</summary>
    public const int InboxDays = 30;

    private readonly IPermissions _permissions = permissions ?? AllowAllPermissions.Instance;

    public bool CanRun(ReportMetadata report) => _permissions.CanRunReport(report.ClrType);

    /// <summary>The reports the caller can run and search (Ctrl+K).</summary>
    public IEnumerable<ReportMetadata> Searchable => models.Current.Reports.Where(r => r.Searchable && CanRun(r));

    /// <summary>Whether there is an engine for the format (without <c>AddDotFoundryReporting</c> there is none).</summary>
    public bool Supports(ReportFormat format) => renderers.Any(r => r.Format == format);

    public Task<ReportOutput> RenderAsync<TReport>(ReportFormat format, object? options = null, IReadOnlyDictionary<Type, IReadOnlyDictionary<string, string>>? filters = null,
        CancellationToken cancellationToken = default) where TReport : ReportBase
    {
        var report = models.Current.FindReport(typeof(TReport))
            ?? throw new PlatformException(T("{0} is not a report of an installed extension.", typeof(TReport).Name));
        return RenderAsync(report, format, new ReportRequest { Options = options, Filters = filters ?? new Dictionary<Type, IReadOnlyDictionary<string, string>>() }, cancellationToken);
    }

    /// <summary>Generates the report immediately.</summary>
    public async Task<ReportOutput> RenderAsync(ReportMetadata report, ReportFormat format, ReportRequest request, CancellationToken cancellationToken = default)
    {
        Require(report);
        var renderer = Renderer(format);
        var model = models.Current;
        using var telemetry = Telemetry.TelemetryContext.Enter(services, model, Telemetry.ExtensionTelemetry.ExtensionOf(model, report.ClrType), report.SourceCaption);
        var started = time.GetTimestamp();
        var rows = -1;
        try
        {
            var data = await ReadAsync(report, request, cancellationToken);
            var content = renderer.Render(data);
            rows = data.RowCount;
            return new ReportOutput(ReportValues.FileName(report, data.Now, renderer.Extension), renderer.ContentType, content, data.RowCount);
        }
        finally
        {
            if (telemetry is { Extension: { } extension })
            {
                var elapsed = time.GetElapsedTime(started);
                var dimensions = new Dictionary<string, string>
                {
                    ["report"] = report.Name, ["format"] = format.ToString(), ["succeeded"] = rows >= 0 ? "true" : "false",
                    ["durationMs"] = ((long)elapsed.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture),
                };
                if (rows >= 0) dimensions["rows"] = rows.ToString(System.Globalization.CultureInfo.InvariantCulture);
                telemetry.Hub.Emit(new Telemetry.TelemetryEvent(Telemetry.TelemetrySignals.ReportGenerated,
                    rows >= 0 ? $"{report.SourceCaption} was generated ({format}, {rows} rows) in {elapsed.TotalSeconds:0.0} s." : $"{report.SourceCaption} failed after {elapsed.TotalSeconds:0.0} s.",
                    rows >= 0 ? DotFoundry.Telemetry.TelemetrySeverity.Information : DotFoundry.Telemetry.TelemetrySeverity.Warning)
                {
                    Extension = extension,
                    Dimensions = dimensions,
                });
            }
        }
    }

    /// <summary>Reads the dataset without rendering it: what the engines receive, and what tests inspect.</summary>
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
        // No CompleteAsync: anything the report code changed is rolled back.
        return data;
    }

    /// <summary>
    /// Puts the report in the requester's inbox and enqueues it in the background. Returns the entry number. It first
    /// deletes that user's entries older than <see cref="InboxDays"/> days.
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
    /// Runs an inbox entry (called by <see cref="ReportJobs"/> in a scope with the requesting user): marks it in progress,
    /// generates the report, stores the file and marks it completed, or failed with the error.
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
            // A list export to Excel goes through the same inbox.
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

    /// <summary>The report options: those received (of its options class) or a new row with the default values.</summary>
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

    /// <summary>Loads the bytes of the <c>[Media]</c> images the PDF layout renders (only for the rows read).</summary>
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
                // An image that no longer exists renders empty.
            }
        }
    }
}

/// <summary>A report request as JSON (for the inbox and its job): options field by field, filters by table, and rows.</summary>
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
/// Background reports on Hangfire's <c>reports</c> queue: opens a scope on the environment and company, impersonates the
/// requester (<see cref="Security.IUserImpersonation"/>) with their language, and runs the entry.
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
            // The requester's language and region ("es-ES|es-ES"): texts, dates and numbers as on their screen.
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
