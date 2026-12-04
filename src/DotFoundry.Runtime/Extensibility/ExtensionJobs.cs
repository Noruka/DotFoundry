using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Extensibility;

/// <summary>
/// Ejecuta los jobs declarados por las extensiones (<see cref="JobAttribute"/>) en Hangfire, cola <c>extensions</c>. Desde el
/// 03/12/2026 todo pasa por la cola de trabajos del entorno: el despachador (<see cref="JobQueue.JobQueueDispatcher"/>) toma las
/// entradas que tocan y encola <see cref="RunEntryAsync"/>, que abre el registro, corre el job en su propia unidad de trabajo
/// (con la empresa de la entrada, como quien la puso preparada) y deja la entrada preparada para la siguiente vez, borrada o
/// en error. <see cref="RunAsync(string, string, string?, Dictionary{string, string}?, Guid?, CancellationToken)"/> ejecuta un
/// job directamente (el kit de pruebas y lo que quedara encolado de antes).
/// <para>
/// 03/12/2026 (auditoría S-02 e informe de solidez, hallazgo 9): un job encolado desde el código corre como quien lo encoló
/// (sus permisos, su código de usuario), y no corre si esa persona o ese cliente ya no existe; los programados corren como
/// el sistema. Una ejecución tiene un tiempo máximo (el de la entrada, <c>DF0386</c>); una entrada en proceso no se vuelve a
/// tomar, así que un recurrente no se solapa consigo mismo.
/// </para>
/// </summary>
public sealed class ExtensionJobRunner(EnvironmentRegistry registry, IServiceScopeFactory scopes, ILogger<ExtensionJobRunner> logger, IServiceProvider services, TimeProvider time)
{
    public const string Queue = "extensions";

    /// <summary>Una ejecución encolada antes del 03/12/2026, sin quien la pidió: corre como el sistema.</summary>
    [Hangfire.Queue(Queue)]
    public Task RunAsync(string environment, string jobId, string? company, Dictionary<string, string>? parameters, CancellationToken cancellationToken)
        => RunAsync(environment, jobId, company, parameters, null, cancellationToken);

    /// <summary>Una ejecución encolada o aplazada desde el código (<see cref="IJobScheduler"/>), como <paramref name="userId"/>.</summary>
    [Hangfire.Queue(Queue)]
    public async Task RunAsync(string environment, string jobId, string? company, Dictionary<string, string>? parameters, Guid? userId, CancellationToken cancellationToken)
    {
        var runtime = registry.Find(environment);
        if (runtime is null) return;
        var job = runtime.Models.Current.Jobs.FirstOrDefault(j => j.Id == jobId);
        if (job is null)
        {
            logger.LogWarning("Job {Job} is not declared in environment {Environment} any more; skipped.", jobId, environment);
            return;
        }
        await RunOnceAsync(runtime, job, company, parameters ?? [], userId, job.TimeoutMinutes, null, cancellationToken);
    }

    /// <summary>
    /// Ejecuta una entrada de la cola que el despachador pasó a «In Process» (03/12/2026): abre su línea del registro y publica
    /// <see cref="JobQueueEntryStarting"/>, corre el job y, en otra transacción, cierra el registro y deja la entrada preparada
    /// para la siguiente vez (recurrente), la borra (de un solo uso) o la reintenta o la da por fallida; después publica
    /// <see cref="JobQueueEntryFinished"/> o <see cref="JobQueueEntryFailed"/>. Una entrada que ya no está en proceso no se ejecuta.
    /// </summary>
    [Hangfire.Queue(Queue), AutomaticRetry(Attempts = 0)]
    public async Task RunEntryAsync(string environment, Guid entryId, CancellationToken cancellationToken)
    {
        var runtime = registry.Find(environment);
        if (runtime is null) return;
        JobQueue.JobQueueEntry entry;
        List<JobQueue.JobQueueParameter> parameters;
        int logNo;
        await using (var scope = runtime.CreateScope(scopes))
        {
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
            await using var context = await factory.CreateDbContextAsync(cancellationToken);
            var found = await context.Set<JobQueue.JobQueueEntry>().AsNoTracking().FirstOrDefaultAsync(e => e.Id == entryId, cancellationToken);
            if (found is not { Status: JobQueue.JobQueueStatus.InProcess }) return;
            entry = found;
            parameters = await context.Set<JobQueue.JobQueueParameter>().AsNoTracking().Where(p => p.EntryId == entryId).ToListAsync(cancellationToken);
            var log = new JobQueue.JobQueueLogEntry
            {
                EntryId = entry.Id, Job = entry.Job, Description = entry.Description, Company = entry.Company, Status = JobQueue.JobQueueLogStatus.InProcess,
                StartedAt = time.GetUtcNow(), Attempt = entry.AttemptCount, UserName = entry.UserName ?? "SYSTEM",
            };
            context.Add(log);
            await context.SaveChangesAsync(cancellationToken);
            logNo = log.EntryNo;
        }
        await PublishAsync(runtime, entry.Company, new JobQueueEntryStarting(entry.Id, entry.Job, entry.Company, entry.AttemptCount), cancellationToken);

        var started = time.GetUtcNow();
        string? error = null, stack = null;
        try
        {
            var job = JobQueue.JobQueueService.Job(runtime.Models.Current, entry);
            JobQueue.JobQueueService.Check(entry, job, parameters);
            var values = parameters.Where(p => p.Value is not null).ToDictionary(p => p.Name, p => p.Value!, StringComparer.OrdinalIgnoreCase);
            var info = new JobQueueEntryInfo(entry.Id, entry.Description ?? job.SourceCaption, entry.AttemptCount, entry.Recurring);
            if (!await RunOnceAsync(runtime, job, job.PerCompany ? entry.Company : null, values, entry.UserId, entry.TimeoutMinutes, info, cancellationToken))
                error = Globalization.Translations.T("{0}, who set the entry to ready, does not exist or cannot sign in any more. Set it to ready again.", entry.UserName ?? entry.UserId.ToString()!);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            var inner = ex is AggregateException { InnerExceptions.Count: 1 } aggregate ? aggregate.InnerExceptions[0] : ex;
            error = inner.Message;
            stack = inner.ToString();
            logger.LogError(ex, "Job queue entry {Entry} ({Job}) failed in {Environment}.", entry.Id, entry.Job, runtime.Name);
        }

        var now = time.GetUtcNow();
        bool retry = false;
        await using (var scope = runtime.CreateScope(scopes))
        {
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
            await using var unit = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
            var context = unit.Context;
            var row = await context.Set<JobQueue.JobQueueEntry>().FirstOrDefaultAsync(e => e.Id == entryId, cancellationToken);
            if (row is not null)
            {
                row.LastRunAt = now;
                row.StartedAt = null;
                if (error is null)
                {
                    if (!row.Recurring)
                        context.Remove(row);
                    else
                    {
                        var zone = JobQueue.JobQueueService.ZoneOf(row, runtime, services.GetService<PlatformOptions>());
                        row.AttemptCount = 0;
                        row.LastError = null;
                        row.NextRunAt = JobQueue.NextRunCalculator.Next(row, now, zone);
                        row.Status = row.NextRunAt is null ? JobQueue.JobQueueStatus.Finished : JobQueue.JobQueueStatus.Ready;
                    }
                }
                else
                    retry = Fail(row, error, now);
            }
            var line = await context.Set<JobQueue.JobQueueLogEntry>().FirstAsync(l => l.EntryNo == logNo, cancellationToken);
            line.Status = error is null ? JobQueue.JobQueueLogStatus.Success : JobQueue.JobQueueLogStatus.Error;
            line.EndedAt = now;
            line.ErrorMessage = JobQueue.JobQueueService.Truncate(error, 2048);
            line.ErrorCallStack = stack;
            JobQueue.JobQueueLogWrites.Allowed.Value = true;
            try { await unit.CompleteAsync(cancellationToken); }
            finally { JobQueue.JobQueueLogWrites.Allowed.Value = false; }
        }
        if (error is null)
            await PublishAsync(runtime, entry.Company, new JobQueueEntryFinished(entry.Id, entry.Job, entry.Company, entry.AttemptCount, now - started), cancellationToken);
        else
            await PublishAsync(runtime, entry.Company, new JobQueueEntryFailed(entry.Id, entry.Job, entry.Company, entry.AttemptCount, error, retry), cancellationToken);
    }

    /// <summary>
    /// Un intento fallido: si quedan intentos, preparada pasados los segundos de espera; si no, en error con el mensaje (un
    /// recurrente en error no vuelve a correr hasta que alguien lo ponga preparado). Devuelve si se reintentará.
    /// </summary>
    public static bool Fail(JobQueue.JobQueueEntry entry, string error, DateTimeOffset now)
    {
        entry.StartedAt = null;
        entry.LastError = JobQueue.JobQueueService.Truncate(error, 2048);
        if (entry.AttemptCount < entry.MaxAttempts)
        {
            entry.Status = JobQueue.JobQueueStatus.Ready;
            entry.NextRunAt = now.AddSeconds(entry.RerunDelaySeconds);
            return true;
        }
        entry.Status = JobQueue.JobQueueStatus.Error;
        entry.NextRunAt = null;
        return false;
    }

    /// <summary>Publica un evento de la cola como el sistema, en la empresa de la entrada; un suscriptor que falla solo se apunta.</summary>
    private async Task PublishAsync<TEvent>(EnvironmentRuntime runtime, string? company, TEvent e, CancellationToken cancellationToken) where TEvent : DotFoundry.Events.IIntegrationEvent
    {
        if (!runtime.Models.Current.SubscribersOf(typeof(TEvent)).Any()) return;
        try
        {
            await using var scope = runtime.CreateScope(scopes, company);
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
            await using var unit = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
            await using (var execution = ExtensionExecution.Begin(unit.Context, scope.ServiceProvider, runtime.Services))
                await scope.ServiceProvider.GetRequiredService<DotFoundry.Events.IEventPublisher>().PublishAsync(e, cancellationToken);
            await unit.CompleteAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "A subscriber of {Event} failed.", typeof(TEvent).Name);
        }
    }

    /// <summary>Corre el job una vez; false si quien lo encoló ya no existe o no puede entrar (no corre).</summary>
    private async Task<bool> RunOnceAsync(EnvironmentRuntime runtime, JobMetadata job, string? company, Dictionary<string, string> parameters, Guid? userId,
        int timeoutMinutes, JobQueueEntryInfo? entry, CancellationToken cancellationToken)
    {
        await using var scope = runtime.CreateScope(scopes, company);
        if (userId is { } id && id != Guid.Empty
            && !await scope.ServiceProvider.GetRequiredService<Security.IUserImpersonation>().ImpersonateAsync(id, cancellationToken))
        {
            logger.LogWarning("Job {Job} was queued by {User}, who does not exist or cannot sign in any more; skipped.", job.Id, id);
            return false;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeoutMinutes > 0)
            timeout.CancelAfter(TimeSpan.FromMinutes(timeoutMinutes));
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        await using var unit = await UnitOfWorkScope.BeginAsync(factory, timeout.Token);
        await using var execution = ExtensionExecution.Begin(unit.Context, scope.ServiceProvider, runtime.Services);
        var instance = (IJob)execution.CreateInstance(job.ClrType);
        var user = scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        logger.LogInformation("Job {Job} starting in {Environment}/{Company} as {User}.", job.Id, runtime.Name, company ?? "(environment)", user.DisplayName);
        try
        {
            // El job corre con los permisos de quien lo encoló (o del sistema) más los indirectos que declara (03/12/2026).
            var frame = execution.EnterCode(job.ClrType.GetMethod(nameof(IJob.RunAsync)), job.ClrType);
            try
            {
                await instance.RunAsync(new JobContext(execution.Data, user, company, parameters, entry, timeout.Token));
                frame?.Check();
            }
            finally
            {
                frame?.Dispose();
            }
            timeout.Token.ThrowIfCancellationRequested();
            await unit.CompleteAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Job {job.Id} ran for more than {timeoutMinutes} minutes and was cancelled; nothing it did was saved. ({HardeningErrors.JobTimeout})");
        }
        logger.LogInformation("Job {Job} finished.", job.Id);
        return true;
    }

    internal static async Task<List<string>> CompaniesAsync(EnvironmentRuntime runtime, CancellationToken cancellationToken)
    {
        await using var context = runtime.CreateContext(new EntityHooksInterceptor(new DevelopmentUser(), TimeProvider.System));
        return await context.Set<Company>().AsNoTracking().OrderBy(c => c.Name).Select(c => c.Name).ToListAsync(cancellationToken);
    }
}

/// <summary>
/// Quita de Hangfire los recurrentes que registraba cada job con cron antes de la cola de trabajos (03/12/2026): ahora la
/// programación está en las entradas del entorno. Se llama al arrancar; sin Hangfire (pruebas) no hace nada.
/// </summary>
public static class LegacyRecurringJobs
{
    public static int Remove(IServiceProvider services)
    {
        if (services.GetService<JobStorage>() is not { } storage || services.GetService<IRecurringJobManager>() is not { } manager) return 0;
        using var connection = storage.GetConnection();
        var stale = Hangfire.Storage.StorageConnectionExtensions.GetRecurringJobs(connection)
            .Where(j => j.Job?.Type == typeof(ExtensionJobRunner) || j.LoadException is not null && j.Id.Contains(':') && !j.Id.StartsWith("dotfoundry:", StringComparison.Ordinal))
            .Select(j => j.Id).ToList();
        foreach (var id in stale)
            manager.RemoveIfExists(id);
        return stale.Count;
    }
}

/// <summary>
/// El <see cref="IJobScheduler"/> de la plataforma (03/12/2026): crea en la cola de trabajos del entorno una entrada de un solo
/// uso, preparada para ahora o pasado el retraso, como quien actúa, en la transacción en curso (una acción que se revierte no
/// deja entrada). Al confirmar despierta al despachador, que no espera al minuto.
/// </summary>
public sealed class HangfireJobScheduler(IServiceProvider services, EnvironmentAccessor session) : IJobScheduler
{
    public Task EnqueueAsync<TJob>(IReadOnlyDictionary<string, string>? parameters = null, string? company = null, CancellationToken cancellationToken = default) where TJob : IJob
        => CreateAsync<TJob>(TimeSpan.Zero, parameters, company, cancellationToken);

    public Task ScheduleAsync<TJob>(TimeSpan delay, IReadOnlyDictionary<string, string>? parameters = null, string? company = null, CancellationToken cancellationToken = default) where TJob : IJob
        => CreateAsync<TJob>(delay < TimeSpan.Zero ? TimeSpan.Zero : delay, parameters, company, cancellationToken);

    private async Task CreateAsync<TJob>(TimeSpan delay, IReadOnlyDictionary<string, string>? parameters, string? company, CancellationToken cancellationToken) where TJob : IJob
    {
        var job = session.Current.Models.Current.FindJob(typeof(TJob))
            ?? throw new InvalidOperationException($"{typeof(TJob).Name} is not a declared job of an installed extension (needs [Job]).");
        var target = job.PerCompany ? company ?? session.CompanyName : null;
        // Quien lo encola (una persona o un cliente M2M); un proceso del sistema no tiene id y su job corre como el sistema.
        var current = services.GetService<ICurrentUser>();
        var user = current?.UserId is { } id && id != Guid.Empty ? id : (Guid?)null;
        if (ExtensionExecution.Current is { } execution)
        {
            new JobQueue.JobQueueService(execution.Db, services).Enqueue(job, target, parameters, delay, user, user is null ? null : current!.DisplayName);
            return;
        }
        var factory = services.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        await using var unit = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        new JobQueue.JobQueueService(unit.Context, services).Enqueue(job, target, parameters, delay, user, user is null ? null : current!.DisplayName);
        await unit.CompleteAsync(cancellationToken);
    }
}
