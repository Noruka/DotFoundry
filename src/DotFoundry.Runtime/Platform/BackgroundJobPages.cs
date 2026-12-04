using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Hangfire;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Platform;

/// <summary>Estado de un trabajo en segundo plano, como los muestra Hangfire.</summary>
public enum JobQueueState
{
    [Style(FieldStyle.Ambiguous)] Scheduled,
    [Style(FieldStyle.StandardAccent)] Enqueued,
    [Style(FieldStyle.Ambiguous)] Processing,
    [Style(FieldStyle.Favorable)] Succeeded,
    [Style(FieldStyle.Unfavorable)] Failed,
}

/// <summary>
/// Un trabajo de la plataforma (crear, copiar o borrar un entorno, validar un paquete de extensión, limpiar archivos) como
/// tabla virtual. Solo para administradores de la plataforma, junto a los entornos (Shiruka, 17/10/2026).
/// </summary>
[Table("platform_job_queue_entry", Type = TableType.Virtual), Caption("Operation")]
public class PlatformJobQueueEntry : TableEntity
{
    [Key, MaxLength(40), Field("id"), Caption("Id")]
    public string Id { get; set; } = string.Empty;

    [Field("state"), Caption("State")]
    public JobQueueState State { get; set; }

    [MaxLength(40), Field("queue"), Caption("Queue")]
    public string? Queue { get; set; }

    /// <summary>Clase y método del trabajo (<c>EnvironmentJobs.CopyAsync</c>).</summary>
    [MaxLength(250), Field("job"), Caption("Job")]
    public string Job { get; set; } = string.Empty;

    /// <summary>El entorno al que afecta (el destino de una copia); vacío si es de toda la plataforma.</summary>
    [MaxLength(40), Field("environment"), Caption("Environment")]
    public string? Environment { get; set; }

    [Field("at"), Caption("At")]
    public DateTimeOffset? At { get; set; }

    [Field("message"), Caption("Message")]
    public string? Message { get; set; }
}

[Page(UsageCategory.Administration), Caption("Operations"), AdminCenterPage]
public class PlatformBackgroundJobList : ListPage<PlatformJobQueueEntry>
{
    protected override void Build(ListBuilder<PlatformJobQueueEntry> list)
    {
        list.Column(j => j.Id).Width(110);
        list.Column(j => j.State).Control(FieldControl.Badge).Width(130);
        list.Column(j => j.Queue).Width(130);
        list.Column(j => j.Job);
        list.Column(j => j.Environment).Width(160);
        list.Column(j => j.At).Width(170);
        list.Column(j => j.Message);
        list.CardPage<PlatformBackgroundJobCard>();
        list.OrderBy(j => j.At, descending: true);
        list.View("Failed", v => v.Where(j => j.State, "Failed"));
        list.View("Running", v => v.Where(j => j.State, "Enqueued|Processing"));
        list.RefreshWhile(j => j.State is JobQueueState.Enqueued or JobQueueState.Processing);
    }

    [PageAction("Environments", Icon = "server", Area = ActionArea.Related)]
    public void Environments(ActionContext<PlatformJobQueueEntry> context) => context.Open<PlatformEnvironmentList>();

    [PageAction("Open dashboard", Icon = "external-link", Promoted = true, Permission = "Read", Tooltip = "The Hangfire dashboard, with the details of every job.")]
    public void Dashboard(ActionContext<PlatformJobQueueEntry> context) => context.Hyperlink(PlatformBackgroundJobSource.DashboardPath);
}

[Page, Caption("Operation"), AdminCenterPage]
public class PlatformBackgroundJobCard : CardPage<PlatformJobQueueEntry>
{
    protected override void Build(CardBuilder<PlatformJobQueueEntry> card)
    {
        card.Group("General", g =>
        {
            g.Field(j => j.Id);
            g.Field(j => j.State).Control(FieldControl.Badge);
            g.Field(j => j.Queue);
            g.Field(j => j.Job);
            g.Field(j => j.Environment);
            g.Field(j => j.At);
        });
        card.Group("Error", g => g.Field(j => j.Message).Control(FieldControl.Textarea).FullWidth());
    }

    [PageAction("Open dashboard", Icon = "external-link", Promoted = true, Permission = "Read", Tooltip = "The Hangfire dashboard, with the details of every job.")]
    public void Dashboard(ActionContext<PlatformJobQueueEntry> context) => context.Hyperlink(PlatformBackgroundJobSource.DashboardPath);
}

/// <summary>
/// Los trabajos de la plataforma («Operations» del centro de administración, 26/11/2026): todos para el personal de la
/// plataforma; los de los entornos de sus organizaciones para un propietario. Reencolar o borrar se hace desde el panel de
/// Hangfire, que es solo del personal de la plataforma.
/// </summary>
public sealed class PlatformBackgroundJobSource(JobStorage storage, IAdminCenterAccess access, ICurrentUser user, EnvironmentRegistry registry) : TableSource<PlatformJobQueueEntry>
{
    /// <summary>Dónde monta el host el panel de Hangfire.</summary>
    public const string DashboardPath = "/jobs";

    public override bool CanAccess(ICurrentUser user) => PlatformErrors.Allowed(access, user);

    public override Task<IReadOnlyList<PlatformJobQueueEntry>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var scope = access.Scope(user);
        IReadOnlyList<PlatformJobQueueEntry> result =
        [
            .. HangfireJobs.Read(storage)
                .Where(j => j.Platform)
                .Where(j => scope.IsStaff || j.Environment is { } name && registry.Find(name) is { IsControlPlane: false } environment && scope.Covers(environment.CustomerCode))
                .Select(j => new PlatformJobQueueEntry { Id = j.Id, State = j.State, Queue = j.Queue, Job = j.Job, Environment = j.Environment, At = j.At, Message = j.Message }),
        ];
        return Task.FromResult(result);
    }
}

/// <summary>Un trabajo de Hangfire con su ámbito: de un entorno (job de extensión) o de la plataforma.</summary>
public sealed record HangfireJob(string Id, JobQueueState State, string? Queue, string Job, DateTimeOffset? At, string? Message,
    bool Platform, string? Environment, string? Company);

/// <summary>
/// Lee los trabajos más recientes de cada estado con la API de monitorización de Hangfire y decide de quién es cada uno
/// (<see cref="Classify"/>): solo los de <see cref="ExtensionJobRunner"/> y los informes son del entorno; el resto es de la plataforma.
/// </summary>
public static class HangfireJobs
{
    /// <summary>Cuántos trabajos de cada estado se leen.</summary>
    public const int PerState = 200;

    public static IReadOnlyList<HangfireJob> Read(JobStorage storage)
    {
        var monitoring = storage.GetMonitoringApi();
        var rows = new List<HangfireJob>();
        foreach (var queue in monitoring.Queues())
            rows.AddRange(monitoring.EnqueuedJobs(queue.Name, 0, PerState).Select(j => Row(j.Key, JobQueueState.Enqueued, j.Value.Job, j.Value.EnqueuedAt, queue: queue.Name)));
        rows.AddRange(monitoring.ScheduledJobs(0, PerState).Select(j => Row(j.Key, JobQueueState.Scheduled, j.Value.Job, j.Value.EnqueueAt)));
        rows.AddRange(monitoring.ProcessingJobs(0, PerState).Select(j => Row(j.Key, JobQueueState.Processing, j.Value.Job, j.Value.StartedAt)));
        rows.AddRange(monitoring.SucceededJobs(0, PerState).Select(j => Row(j.Key, JobQueueState.Succeeded, j.Value.Job, j.Value.SucceededAt)));
        rows.AddRange(monitoring.FailedJobs(0, PerState).Select(j => Row(j.Key, JobQueueState.Failed, j.Value.Job, j.Value.FailedAt, j.Value.ExceptionMessage ?? j.Value.Reason)));
        // Un trabajo puede salir en dos listas mientras cambia de estado: se queda el más reciente.
        return [.. rows.GroupBy(r => r.Id).Select(g => g.OrderByDescending(r => r.At).First())];
    }

    /// <summary>
    /// De quién es un trabajo: un job de extensión es del entorno que recibe (y de la empresa, si la lleva); crear, copiar
    /// y borrar entornos, validar paquetes y el resto son de la plataforma, con el entorno al que afectan si lo hay. Un
    /// trabajo cuya clase ya no se puede cargar (<paramref name="job"/> null) es de la plataforma.
    /// </summary>
    public static (bool Platform, string? Environment, string? Company) Classify(Hangfire.Common.Job? job)
    {
        if (job is null)
            return (true, null, null);
        string? Arg(int index) => index < job.Args.Count ? job.Args[index] as string : null;
        if (job.Type == typeof(ExtensionJobRunner))
            return (false, Arg(0), job.Method.Name == nameof(ExtensionJobRunner.RunAsync) ? Arg(2) : null);
        // Un informe en segundo plano es del entorno y la empresa en que se pidió (13/11/2026).
        if (job.Type == typeof(Reports.ReportJobs))
            return (false, Arg(0), Arg(1));
        if (job.Type == typeof(EnvironmentJobs))
            return (true, job.Method.Name == nameof(EnvironmentJobs.CopyAsync) ? Arg(1) : Arg(0), null);
        if (job.Type == typeof(ExtensionValidationJob))
            return (true, Arg(0), null);
        return (true, null, null);
    }

    /// <summary>El nombre que se enseña: la clase del job de la extensión, o clase y método de un trabajo de la plataforma.</summary>
    public static string Describe(Hangfire.Common.Job? job, bool platform)
    {
        if (job is null)
            return string.Empty;
        if (!platform && job.Args.Count > 1 && job.Args[1] is string jobId)
            return jobId;
        return $"{job.Type.Name}.{job.Method.Name}";
    }

    private static HangfireJob Row(string id, JobQueueState state, Hangfire.Common.Job? job, DateTime? at, string? message = null, string? queue = null)
    {
        var (platform, environment, company) = Classify(job);
        // Hangfire solo guarda la cola en el trabajo si se dio al encolar; si no, es la de su atributo [Queue].
        queue ??= job?.Queue ?? job?.Method.GetCustomAttribute<QueueAttribute>()?.Queue;
        return new(id, state, queue, Describe(job, platform),
            at is { } utc ? new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)) : null, message, platform, environment, company);
    }
}
