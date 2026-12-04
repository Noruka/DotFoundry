using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.JobQueue;

/// <summary>Ajustes de la cola de trabajos del host (sección <c>DotFoundry:JobQueue</c>, todos con valor por defecto).</summary>
public sealed class JobQueueOptions
{
    public const string Section = "DotFoundry:JobQueue";

    /// <summary>Cada cuánto mira el despachador las entradas que tocan (además de cuando se confirma una).</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Entradas que toma como mucho en cada pasada y entorno.</summary>
    public int BatchSize { get; set; } = 50;

    /// <summary>Días que se guarda el registro de ejecuciones.</summary>
    public int LogRetentionDays { get; set; } = 30;

    /// <summary>Margen sobre el tiempo máximo de una entrada antes de darla por caída si sigue en proceso.</summary>
    public TimeSpan StuckGrace { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>Errores de la cola en tiempo de ejecución (tramo DF0260–DF0269; los del compilador están en MetadataErrorCodes).</summary>
public static class JobQueueErrors
{
    /// <summary>La entrada no se puede ejecutar: su job no está instalado, le falta o le sobra la empresa, o un parámetro obligatorio.</summary>
    public const string EntryNotRunnable = "DF0263";

    /// <summary>La entrada no existe (<c>IJobQueue</c>).</summary>
    public const string EntryNotFound = "DF0264";
}

/// <summary>
/// Las operaciones de la cola sobre una unidad de trabajo (03/12/2026): crear una entrada, ponerla preparada, en espera o a
/// ejecutar ahora, con las comprobaciones de siempre. Las usan sus páginas, <see cref="IJobQueue"/>, <see cref="IJobScheduler"/>
/// y la siembra al instalar. Despertar al despachador va al confirmar la transacción.
/// </summary>
public sealed class JobQueueService(PlatformDbContext db, IServiceProvider services) : IJobQueue
{
    private EnvironmentRuntime Runtime => services.GetRequiredService<EnvironmentAccessor>().Current;
    private TimeProvider Time => services.GetService<TimeProvider>() ?? TimeProvider.System;

    public async Task<Guid> CreateAsync<TJob>(JobQueueEntryOptions options, CancellationToken cancellationToken = default) where TJob : IJob
    {
        var job = db.Metadata.Jobs.FirstOrDefault(j => j.ClrType == typeof(TJob))
            ?? throw new PlatformException(T("{0} is not a declared job of an installed extension (it needs [Job]).", typeof(TJob).Name) + $" ({JobQueueErrors.EntryNotRunnable})");
        var company = job.PerCompany ? options.Company ?? services.GetService<ICompanyContext>()?.CompanyName : null;
        var entry = New(job, company);
        entry.Description = options.Description ?? entry.Description;
        entry.Recurring = options.Recurring;
        entry.RunOn = options.Days;
        entry.StartingTime = options.StartingTime;
        entry.EndingTime = options.EndingTime;
        entry.MinutesBetweenRuns = Math.Max(0, options.MinutesBetweenRuns);
        entry.Cron = options.Cron;
        entry.TimeZone = options.TimeZone;
        entry.EarliestStartAt = options.EarliestStartAt;
        entry.ExpiresAt = options.ExpiresAt;
        entry.MaxAttempts = Math.Max(1, options.MaxAttempts ?? entry.MaxAttempts);
        entry.RerunDelaySeconds = Math.Max(0, options.RerunDelaySeconds ?? entry.RerunDelaySeconds);
        entry.TimeoutMinutes = Math.Max(0, options.TimeoutMinutes ?? entry.TimeoutMinutes);
        entry.Category = options.Category ?? entry.Category;
        var parameters = Parameters(job, entry.Id, options.Parameters);
        await EnsureCategoryAsync(db, entry.Category, cancellationToken);
        db.Add(entry);
        db.AddRange(parameters);
        if (!options.OnHold)
            Ready(entry, job, parameters, Now, Zone(entry), services.GetService<ICurrentUser>());
        WakeOnCommit();
        return entry.Id;
    }

    public async Task SetReadyAsync(Guid entryId, CancellationToken cancellationToken = default)
    {
        var entry = await FindAsync(entryId, cancellationToken);
        var parameters = await db.Set<JobQueueParameter>().Where(p => p.EntryId == entryId).ToListAsync(cancellationToken);
        Ready(entry, Job(db.Metadata, entry), parameters, Now, Zone(entry), services.GetService<ICurrentUser>());
        WakeOnCommit();
    }

    public async Task SetOnHoldAsync(Guid entryId, CancellationToken cancellationToken = default)
        => OnHold(await FindAsync(entryId, cancellationToken));

    public async Task RunNowAsync(Guid entryId, CancellationToken cancellationToken = default)
    {
        var entry = await FindAsync(entryId, cancellationToken);
        var parameters = await db.Set<JobQueueParameter>().Where(p => p.EntryId == entryId).ToListAsync(cancellationToken);
        RunNow(entry, Job(db.Metadata, entry), parameters, Now, services.GetService<ICurrentUser>());
        WakeOnCommit();
    }

    /// <summary>
    /// Una ejecución de un solo uso de <see cref="IJobScheduler"/>: preparada para <paramref name="delay"/>, como quien la encola
    /// (<paramref name="userId"/>), con sus parámetros y la empresa.
    /// </summary>
    public Guid Enqueue(JobMetadata job, string? company, IReadOnlyDictionary<string, string>? parameters, TimeSpan delay, Guid? userId, string? userName)
    {
        var entry = New(job, company);
        entry.Status = JobQueueStatus.Ready;
        entry.NextRunAt = Now + delay;
        entry.UserId = userId;
        entry.UserName = Truncate(userName, 100);
        db.Add(entry);
        db.AddRange(Parameters(job, entry.Id, parameters));
        WakeOnCommit();
        return entry.Id;
    }

    private DateTimeOffset Now => Time.GetUtcNow();

    private TimeZoneInfo Zone(JobQueueEntry entry) => ZoneOf(entry, Runtime, services.GetService<PlatformOptions>());

    private async Task<JobQueueEntry> FindAsync(Guid id, CancellationToken cancellationToken)
        => await db.Set<JobQueueEntry>().FirstOrDefaultAsync(e => e.Id == id, cancellationToken)
           ?? throw new PlatformException(T("The job queue entry {0} does not exist.", id) + $" ({JobQueueErrors.EntryNotFound})");

    private void WakeOnCommit()
    {
        if (services.GetService<JobQueueDispatcher>() is { } dispatcher)
            db.OnCommitted(dispatcher.Wake);
    }

    // ---- Lo común a las páginas, la siembra y la ejecución ----

    /// <summary>Una entrada nueva del job con los valores de <c>[Job]</c>, en espera.</summary>
    public static JobQueueEntry New(JobMetadata job, string? company) => new()
    {
        Id = Guid.CreateVersion7(),
        Job = job.Id,
        Description = Truncate(job.SourceCaption, 250),
        Company = job.PerCompany ? company : null,
        Status = JobQueueStatus.OnHold,
        MaxAttempts = job.MaxAttempts,
        RerunDelaySeconds = job.RerunDelaySeconds,
        TimeoutMinutes = job.TimeoutMinutes,
        Category = job.Category,
    };

    /// <summary>Las filas de parámetros: los declarados (vacíos si no llegan) más los que llegan sin declarar.</summary>
    public static List<JobQueueParameter> Parameters(JobMetadata job, Guid entryId, IReadOnlyDictionary<string, string>? values)
    {
        var rows = job.Parameters.Select(p => new JobQueueParameter
        {
            EntryId = entryId,
            Name = p.Name,
            Value = values?.FirstOrDefault(v => v.Key.Equals(p.Name, StringComparison.OrdinalIgnoreCase)).Value,
            Hint = Hint(p),
        }).ToList();
        foreach (var (name, value) in values ?? new Dictionary<string, string>())
            if (!rows.Any(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                rows.Add(new JobQueueParameter { EntryId = entryId, Name = Truncate(name, 50)!, Value = value });
        return rows;
    }

    /// <summary>Lo que se enseña de un parámetro declarado: obligatorio y su descripción.</summary>
    public static string? Hint(JobParameterMetadata parameter)
        => Truncate(parameter.Required ? (parameter.Description is { Length: > 0 } d ? $"{T("Required")}. {d}" : T("Required")) : parameter.Description, 250);

    /// <summary>El job de la entrada en el modelo, o un error que explica que no está instalado.</summary>
    public static JobMetadata Job(MetadataModel model, JobQueueEntry entry)
        => model.Jobs.FirstOrDefault(j => j.Id.Equals(entry.Job, StringComparison.OrdinalIgnoreCase))
           ?? throw new PlatformException(T("The job {0} is not declared by any installed extension.", entry.Job) + $" ({JobQueueErrors.EntryNotRunnable})");

    /// <summary>
    /// Lo que impide ponerla preparada o ejecutarla: el job no instalado, sin empresa en un job por empresa (o con ella en uno
    /// por entorno), un recurrente sin días ni cron, un cron mal escrito, una zona que no existe o un parámetro obligatorio vacío.
    /// </summary>
    public static void Check(JobQueueEntry entry, JobMetadata job, IEnumerable<JobQueueParameter> parameters)
    {
        void Fail(string message) => throw new PlatformException(message + $" ({JobQueueErrors.EntryNotRunnable})");
        if (job.PerCompany && string.IsNullOrWhiteSpace(entry.Company))
            Fail(T("The job {0} runs per company: choose the company of the entry.", job.Id));
        if (!job.PerCompany && !string.IsNullOrWhiteSpace(entry.Company))
            Fail(T("The job {0} runs once for the environment: leave the company empty.", job.Id));
        if (entry.Recurring && string.IsNullOrWhiteSpace(entry.Cron) && entry.RunOn == JobQueueDays.None)
            Fail(T("Mark at least one day for a recurring entry, or give it a cron expression."));
        if (!string.IsNullOrWhiteSpace(entry.Cron) && NextRunCalculator.Parse(entry.Cron) is null)
            Fail(T("'{0}' is not a cron expression of five fields (minute hour day month weekday).", entry.Cron));
        if (!string.IsNullOrWhiteSpace(entry.TimeZone) && UserTimeZone.Find(entry.TimeZone) is null)
            Fail(T("'{0}' is not a time zone.", entry.TimeZone));
        var missing = job.Parameters.Where(p => p.Required && !parameters.Any(v => v.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(v.Value)))
            .Select(p => p.Name).ToList();
        if (missing.Count > 0)
            Fail(T("Fill in the required parameters: {0}.", string.Join(", ", missing)));
    }

    /// <summary>La pone preparada: comprueba, calcula la próxima ejecución, pone a cero los intentos y la apunta a quien actúa.</summary>
    public static void Ready(JobQueueEntry entry, JobMetadata job, IEnumerable<JobQueueParameter> parameters, DateTimeOffset now, TimeZoneInfo zone, ICurrentUser? user)
    {
        if (entry.Status == JobQueueStatus.InProcess)
            throw new PlatformException(T("The entry is running; wait until it finishes."));
        Check(entry, job, parameters);
        var next = NextRunCalculator.Next(entry, now.AddSeconds(-1), zone)
            ?? throw new PlatformException(T("The entry has expired: there is no run before {0}.", entry.ExpiresAt!) + $" ({JobQueueErrors.EntryNotRunnable})");
        entry.Status = JobQueueStatus.Ready;
        entry.NextRunAt = next;
        entry.AttemptCount = 0;
        entry.LastError = null;
        Assign(entry, user);
    }

    public static void OnHold(JobQueueEntry entry)
    {
        if (entry.Status == JobQueueStatus.InProcess)
            throw new PlatformException(T("The entry is running; wait until it finishes."));
        entry.Status = JobQueueStatus.OnHold;
        entry.NextRunAt = null;
    }

    /// <summary>Una ejecución enseguida sin cambiar la programación: preparada para ahora.</summary>
    public static void RunNow(JobQueueEntry entry, JobMetadata job, IEnumerable<JobQueueParameter> parameters, DateTimeOffset now, ICurrentUser? user)
    {
        if (entry.Status == JobQueueStatus.InProcess)
            throw new PlatformException(T("The entry is running; wait until it finishes."));
        Check(entry, job, parameters);
        entry.Status = JobQueueStatus.Ready;
        entry.NextRunAt = now;
        entry.AttemptCount = 0;
        entry.LastError = null;
        Assign(entry, user);
    }

    private static void Assign(JobQueueEntry entry, ICurrentUser? user)
    {
        // El job corre como quien la pone preparada; un proceso del sistema no tiene id y corre como el sistema.
        entry.UserId = user?.UserId is { } id && id != Guid.Empty ? id : null;
        entry.UserName = entry.UserId is null ? null : Truncate(user!.DisplayName, 100);
    }

    /// <summary>La zona de las horas de la entrada: la suya, la del entorno, la de la plataforma o UTC.</summary>
    public static TimeZoneInfo ZoneOf(JobQueueEntry entry, EnvironmentRuntime? runtime, PlatformOptions? options)
        => UserTimeZone.Find(entry.TimeZone) ?? UserTimeZone.Find(runtime?.TimeZone) ?? UserTimeZone.Find(options?.TimeZone) ?? TimeZoneInfo.Utc;

    /// <summary>Crea la categoría si no existe (la de un <c>[Job(Category)]</c>).</summary>
    public static async Task EnsureCategoryAsync(PlatformDbContext db, string? category, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(category)) return;
        if (db.ChangeTracker.Entries<JobQueueCategory>().Any(e => e.Entity.Code == category)) return;
        if (!await db.Set<JobQueueCategory>().AnyAsync(c => c.Code == category, cancellationToken))
            db.Add(new JobQueueCategory { Code = category, Description = category });
    }

    public static string? Truncate(string? text, int length) => text is { } t && t.Length > length ? t[..length] : text;
}

/// <summary>
/// Las entradas que crea la instalación (03/12/2026): por cada <c>[Job(Cron)]</c>, una entrada preparada y recurrente con ese
/// cron en UTC (una por empresa si es por empresa), si no hay ya una sembrada de ese job y empresa; lo que el administrador
/// cambie después no lo pisa nadie. Las entradas de jobs que ya no están en el modelo (extensión desinstalada) pasan a espera.
/// </summary>
public static class JobQueueSeeder
{
    public static async Task SyncAsync(IDbContextFactory<PlatformDbContext> factory, MetadataModel model, IReadOnlyList<string> companies, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await using var unit = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        var context = unit.Context;
        if (context.Metadata.FindTable(typeof(JobQueueEntry)) is null) return;
        var entries = await context.Set<JobQueueEntry>().ToListAsync(cancellationToken);
        var jobs = model.Jobs.ToDictionary(j => j.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var job in model.Jobs.Where(j => j.Cron is not null))
        {
            foreach (var company in job.PerCompany ? companies.Select(c => (string?)c) : [null])
            {
                if (entries.Any(e => e.Seeded && e.Job.Equals(job.Id, StringComparison.OrdinalIgnoreCase) && e.Company == company)) continue;
                var entry = JobQueueService.New(job, company);
                entry.Recurring = true;
                entry.Cron = job.Cron;
                entry.TimeZone = "UTC";
                entry.Seeded = true;
                entry.Status = JobQueueStatus.Ready;
                entry.NextRunAt = NextRunCalculator.Next(entry, now, TimeZoneInfo.Utc);
                await JobQueueService.EnsureCategoryAsync(context, entry.Category, cancellationToken);
                context.Add(entry);
                context.AddRange(JobQueueService.Parameters(job, entry.Id, null));
            }
        }
        foreach (var entry in entries.Where(e => !jobs.ContainsKey(e.Job) && e.Status is JobQueueStatus.Ready or JobQueueStatus.Error))
        {
            entry.Status = JobQueueStatus.OnHold;
            entry.NextRunAt = null;
            entry.LastError = JobQueueService.Truncate(T("The extension of the job {0} is not installed.", entry.Job), 2048);
        }
        await unit.CompleteAsync(cancellationToken);
    }
}
