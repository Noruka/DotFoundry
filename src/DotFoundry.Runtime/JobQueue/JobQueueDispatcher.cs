using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.JobQueue;

/// <summary>
/// El despachador de la cola de trabajos (03/12/2026): cada <see cref="JobQueueOptions.Interval"/>, y enseguida cuando se
/// confirma una entrada preparada (<see cref="Wake"/>), recorre los entornos, pasa a error las entradas que se quedaron en
/// proceso (el servidor se reinició: más allá de su tiempo máximo y un margen), toma con <c>FOR UPDATE SKIP LOCKED</c> las
/// preparadas cuya hora llegó (una por categoría, y ninguna de una categoría que ya tiene otra en marcha), las pasa a
/// <see cref="JobQueueStatus.InProcess"/> y encola su ejecución en Hangfire (<see cref="ExtensionJobRunner.RunEntryAsync"/>).
/// Con varias instancias del host no se ejecuta nada dos veces. La tabla manda; Hangfire solo ejecuta.
/// </summary>
public sealed class JobQueueDispatcher(EnvironmentRegistry registry, IServiceScopeFactory scopes, JobQueueOptions options, TimeProvider time,
    IServiceProvider services, ILogger<JobQueueDispatcher> logger) : BackgroundService
{
    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>Despierta al despachador (se confirmó una entrada preparada): no espera a la siguiente pasada.</summary>
    public void Wake()
    {
        try { if (_wake.CurrentCount == 0) _wake.Release(); }
        catch (SemaphoreFullException) { }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Dispatching the job queue failed.");
            }
            try
            {
                await _wake.WaitAsync(options.Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Una pasada por todos los entornos; encola en Hangfire lo que toma.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var total = 0;
        foreach (var environment in registry.Environments.Where(e => !e.IsControlPlane))
        {
            try
            {
                total += (await RunAsync(environment, inline: false, cancellationToken)).Count;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Dispatching the job queue of {Environment} failed.", environment.Name);
            }
        }
        return total;
    }

    /// <summary>
    /// Una pasada por la cola de un entorno: recupera las caídas y toma lo que toca. Con <paramref name="inline"/> (pruebas)
    /// ejecuta aquí mismo cada entrada tomada, una tras otra, en vez de encolarla en Hangfire.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> RunAsync(EnvironmentRuntime environment, bool inline = false, CancellationToken cancellationToken = default)
    {
        List<Guid> claimed;
        await using (var scope = environment.CreateScope(scopes))
        {
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
            await using var context = await factory.CreateDbContextAsync(cancellationToken);
            if (context.Metadata.FindTable(typeof(JobQueueEntry)) is null) return [];
            var now = time.GetUtcNow();
            await RecoverAsync(context, environment, now, cancellationToken);
            // Nada que toque (lo normal): ni transacción.
            if (!await context.Set<JobQueueEntry>().AnyAsync(e => e.Status == JobQueueStatus.Ready && e.NextRunAt <= now, cancellationToken))
                return [];
            claimed = await ClaimAsync(context, now, cancellationToken);
        }
        foreach (var id in claimed)
        {
            if (inline)
            {
                await using var scope = environment.CreateScope(scopes);
                await scope.ServiceProvider.GetRequiredService<ExtensionJobRunner>().RunEntryAsync(environment.Name, id, cancellationToken);
            }
            else
            {
                var client = services.GetRequiredService<IBackgroundJobClient>();
                var name = environment.Name;
                client.Enqueue<ExtensionJobRunner>(runner => runner.RunEntryAsync(name, id, CancellationToken.None));
            }
        }
        return claimed;
    }

    /// <summary>Pasa a «In Process» lo que toca, una por categoría y ninguna de una categoría ocupada.</summary>
    private async Task<List<Guid>> ClaimAsync(PlatformDbContext context, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var candidates = await context.Set<JobQueueEntry>()
            .Where(e => e.Status == JobQueueStatus.Ready && e.NextRunAt <= now)
            .OrderBy(e => e.NextRunAt).Take(options.BatchSize)
            .ForUpdate(LockWait.SkipLocked)
            .ToListAsync(cancellationToken);
        var busy = (await context.Set<JobQueueEntry>().AsNoTracking()
            .Where(e => e.Status == JobQueueStatus.InProcess && e.Category != null)
            .Select(e => e.Category!).Distinct().ToListAsync(cancellationToken)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var claimed = new List<Guid>();
        foreach (var entry in candidates)
        {
            if (entry.Category is { Length: > 0 } category && !busy.Add(category))
                continue; // Otra de su categoría está en marcha (o se acaba de tomar): espera a la siguiente pasada.
            entry.Status = JobQueueStatus.InProcess;
            entry.StartedAt = now;
            entry.AttemptCount++;
            claimed.Add(entry.Id);
        }
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return claimed;
    }

    /// <summary>
    /// Las entradas en proceso más allá de su tiempo máximo (o de un día sin él) y un margen: el proceso que las ejecutaba se
    /// detuvo. Pasan a error, o a la cola si les quedan intentos, y su línea del registro se cierra con el motivo.
    /// </summary>
    private async Task RecoverAsync(PlatformDbContext context, EnvironmentRuntime environment, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var running = await context.Set<JobQueueEntry>().Where(e => e.Status == JobQueueStatus.InProcess).ToListAsync(cancellationToken);
        var stuck = running.Where(e => e.StartedAt is { } started
            && started + (e.TimeoutMinutes > 0 ? TimeSpan.FromMinutes(e.TimeoutMinutes) : TimeSpan.FromDays(1)) + options.StuckGrace < now).ToList();
        if (stuck.Count == 0) return;
        var message = T("The process that ran the entry stopped (the server restarted or the job hung).");
        foreach (var entry in stuck)
        {
            logger.LogWarning("Job queue entry {Entry} ({Job}) of {Environment} was still in process since {Started}; marked as failed.", entry.Id, entry.Job, environment.Name, entry.StartedAt);
            ExtensionJobRunner.Fail(entry, message, now);
            var ids = new[] { entry.Id };
            await context.Set<JobQueueLogEntry>().Where(l => ids.Contains(l.EntryId) && l.Status == JobQueueLogStatus.InProcess)
                .ExecuteUpdateAsync(u => u.SetProperty(l => l.Status, JobQueueLogStatus.Error).SetProperty(l => l.EndedAt, now).SetProperty(l => l.ErrorMessage, message), cancellationToken);
        }
        await context.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>Borra el registro de ejecuciones más antiguo que <see cref="JobQueueOptions.LogRetentionDays"/> en cada entorno (job diario).</summary>
public sealed class JobQueueLogRetention(EnvironmentRegistry registry, IServiceScopeFactory scopes, JobQueueOptions options, TimeProvider time, ILogger<JobQueueLogRetention> logger)
{
    public const string RecurringJobId = "dotfoundry:job-queue-log-retention";

    [Queue("default"), AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        foreach (var environment in registry.Environments.Where(e => !e.IsControlPlane))
        {
            try
            {
                await using var scope = environment.CreateScope(scopes);
                await CleanAsync(scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), options.LogRetentionDays, time.GetUtcNow(), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Cleaning the job queue log of {Environment} failed.", environment.Name);
            }
        }
    }

    public static async Task<int> CleanAsync(IDbContextFactory<PlatformDbContext> factory, int days, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        if (context.Metadata.FindTable(typeof(JobQueueLogEntry)) is null) return 0;
        var cutoff = now.AddDays(-Math.Max(1, days));
        return await context.Set<JobQueueLogEntry>().Where(l => l.StartedAt < cutoff && l.Status != JobQueueLogStatus.InProcess).ExecuteDeleteAsync(cancellationToken);
    }
}

/// <summary>Los servicios de la cola de trabajos (03/12/2026).</summary>
public static class JobQueueServiceCollectionExtensions
{
    /// <summary>
    /// El despachador y la retención del registro. Con <paramref name="dispatch"/> el despachador corre como servicio de fondo
    /// (el host); sin él (pruebas), se llama a mano con <see cref="JobQueueDispatcher.RunAsync"/>.
    /// </summary>
    public static IServiceCollection AddDotFoundryJobQueue(this IServiceCollection services, JobQueueOptions options, bool dispatch)
    {
        services.AddSingleton(options);
        services.AddSingleton<JobQueueDispatcher>();
        services.AddSingleton<JobQueueLogRetention>();
        services.AddScoped<DotFoundry.Jobs.IJobQueue>(provider => new JobQueueService(ExtensionExecution.Required.Db, provider));
        if (dispatch) services.AddHostedService(provider => provider.GetRequiredService<JobQueueDispatcher>());
        return services;
    }
}
