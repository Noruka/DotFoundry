using System.ComponentModel.DataAnnotations;
using DotFoundry.Jobs;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Platform;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.JobQueue;

// La cola de trabajos del entorno (03/12/2026, punto 3.3 del repaso): las entradas que el administrador crea, pausa, programa
// y relanza, sus parámetros, el registro de cada ejecución y las categorías. Todas son del entorno (DataPerCompany = false):
// una entrada lleva la empresa en una columna (vacía en un job por entorno). La tabla manda y Hangfire solo ejecuta lo que el
// despachador saca de ella. Ver docs/runtime.md, «Cola de trabajos».

/// <summary>El estado de una entrada de la cola.</summary>
public enum JobQueueStatus
{
    [Style(FieldStyle.StandardAccent)] Ready,
    [Caption("In Process"), Style(FieldStyle.Ambiguous)] InProcess,
    [Style(FieldStyle.Unfavorable)] Error,
    [Caption("On Hold"), Style(FieldStyle.Subordinate)] OnHold,
    [Style(FieldStyle.Favorable)] Finished,
}

/// <summary>El resultado de una ejecución en el registro.</summary>
public enum JobQueueLogStatus
{
    [Caption("In Process"), Style(FieldStyle.Ambiguous)] InProcess,
    [Style(FieldStyle.Favorable)] Success,
    [Style(FieldStyle.Unfavorable)] Error,
}

/// <summary>
/// Una entrada de la cola: qué job, en qué empresa, cuándo (una vez, o recurrente por días, ventana y minutos, o por cron) y
/// con cuántos intentos. La crea el administrador (en espera), la instalación de una extensión desde <c>[Job(Cron)]</c>
/// (preparada, <see cref="Seeded"/>), <see cref="IJobQueue"/> o <see cref="IJobScheduler"/> (de un solo uso).
/// </summary>
[Table("job_queue_entry", DataPerCompany = false), Caption("Job Queue Entry"), NoChangeLog]
[Index(nameof(Status), nameof(NextRunAt))]
public class JobQueueEntry : TableEntity
{
    [Key, Field("id"), Caption("Id")]
    public Guid Id { get; set; }

    /// <summary>El job, como <c>extensión:nombre</c> (<c>fabrikam.vehicles:add-daily-mileage</c>).</summary>
    [MaxLength(250)]
    [TableRelation(typeof(JobDefinition), DisplayField = nameof(JobDefinition.Caption))]
    [Field("job"), Caption("Job")]
    public string Job { get; set; } = string.Empty;

    [MaxLength(250)]
    [Field("description"), Caption("Description")]
    public string? Description { get; set; }

    /// <summary>La empresa en un job por empresa; vacía en uno por entorno.</summary>
    [MaxLength(30)]
    [TableRelation(typeof(Company), OnDelete = RelationDelete.Cascade)]
    [Field("company"), Caption("Company")]
    public string? Company { get; set; }

    [Field("status"), Caption("Status")]
    public JobQueueStatus Status { get; set; } = JobQueueStatus.OnHold;

    /// <summary>Sin recurrencia corre una vez y la entrada se borra al acabar bien (el registro queda).</summary>
    [Field("recurring"), Caption("Recurring")]
    public bool Recurring { get; set; }

    [Field("run_on"), Caption("Run On")]
    public JobQueueDays RunOn { get; set; } = JobQueueDays.All;

    [Field("starting_time"), Caption("Starting Time")]
    public TimeOnly? StartingTime { get; set; }

    [Field("ending_time"), Caption("Ending Time")]
    public TimeOnly? EndingTime { get; set; }

    /// <summary>0: una vez al día, a la hora de inicio.</summary>
    [MinValue(0)]
    [Field("minutes_between_runs"), Caption("Minutes between Runs")]
    public int MinutesBetweenRuns { get; set; }

    /// <summary>Alternativa avanzada: si está, manda sobre días, ventana y minutos.</summary>
    [MaxLength(100)]
    [Field("cron"), Caption("Cron Expression")]
    public string? Cron { get; set; }

    /// <summary>Zona IANA de las horas; vacía, la del entorno.</summary>
    [MaxLength(64)]
    [TableRelation(typeof(PlatformTimeZone), DisplayField = nameof(PlatformTimeZone.Name))]
    [Field("time_zone"), Caption("Time Zone")]
    public string? TimeZone { get; set; }

    [Field("earliest_start_at"), Caption("Earliest Start")]
    public DateTimeOffset? EarliestStartAt { get; set; }

    [Field("expires_at"), Caption("Expires At")]
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>Cuándo le toca; la calcula la plataforma al ponerla preparada y tras cada ejecución.</summary>
    [Field("next_run_at"), Caption("Next Run")]
    public DateTimeOffset? NextRunAt { get; set; }

    [MinValue(1)]
    [Field("max_attempts"), Caption("Maximum Attempts")]
    public int MaxAttempts { get; set; } = 1;

    [MinValue(0)]
    [Field("rerun_delay_seconds"), Caption("Rerun Delay (sec.)")]
    public int RerunDelaySeconds { get; set; } = 60;

    /// <summary>Intentos de la ejecución en curso; vuelve a 0 tras un éxito y al ponerla preparada.</summary>
    [Field("attempt_count"), Caption("Attempts")]
    public int AttemptCount { get; set; }

    /// <summary>Minutos que puede durar una ejecución; 0, sin límite.</summary>
    [MinValue(0)]
    [Field("timeout_minutes"), Caption("Timeout (min.)")]
    public int TimeoutMinutes { get; set; } = 60;

    [MaxLength(20)]
    [TableRelation(typeof(JobQueueCategory), DisplayField = nameof(JobQueueCategory.Description))]
    [Field("category"), Caption("Category")]
    public string? Category { get; set; }

    /// <summary>Quién la puso preparada por última vez (o la encoló): el job corre como esa persona; vacío, como el sistema.</summary>
    [Field("user_id"), Caption("User Id")]
    public Guid? UserId { get; set; }

    [MaxLength(100)]
    [Field("user_name"), Caption("User")]
    public string? UserName { get; set; }

    [Field("started_at"), Caption("Started At")]
    public DateTimeOffset? StartedAt { get; set; }

    [Field("last_run_at"), Caption("Last Run")]
    public DateTimeOffset? LastRunAt { get; set; }

    [MaxLength(2048)]
    [Field("last_error"), Caption("Last Error")]
    public string? LastError { get; set; }

    /// <summary>La creó la instalación de la extensión desde <c>[Job(Cron = …)]</c>.</summary>
    [Field("seeded"), Caption("Created by Installation")]
    public bool Seeded { get; set; }

    public override void OnInsert()
    {
        if (Id == Guid.Empty) Id = Guid.CreateVersion7();
    }

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(Cron) && !string.IsNullOrWhiteSpace(Cron) && NextRunCalculator.Parse(Cron) is null)
            throw new FieldValidationException(fieldName, T("'{0}' is not a cron expression of five fields (minute hour day month weekday).", Cron));
        if (fieldName == nameof(TimeZone) && !string.IsNullOrWhiteSpace(TimeZone) && UserTimeZone.Find(TimeZone) is null)
            throw new FieldValidationException(fieldName, T("'{0}' is not a time zone.", TimeZone));
    }
}

/// <summary>Un parámetro de una entrada: el nombre y el valor en texto que recibe <c>JobContext.Parameters</c>.</summary>
[Table("job_queue_parameter", DataPerCompany = false), Caption("Job Queue Parameter"), NoChangeLog]
public class JobQueueParameter : TableEntity
{
    [Key]
    [TableRelation(typeof(JobQueueEntry), OnDelete = RelationDelete.Cascade)]
    [Field("entry_id"), Caption("Entry Id")]
    public Guid EntryId { get; set; }

    [Key, MaxLength(50)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(2048)]
    [Field("value"), Caption("Value")]
    public string? Value { get; set; }

    /// <summary>Lo que dice <c>[JobParameter]</c> del parámetro (obligatorio, descripción); lo rellena la plataforma.</summary>
    [MaxLength(250)]
    [Field("hint"), Caption("Description")]
    public string? Hint { get; set; }
}

/// <summary>Una ejecución de una entrada: cuándo empezó y acabó, cómo, el intento y el error con su pila.</summary>
[Table("job_queue_log_entry", DataPerCompany = false), Caption("Job Queue Log Entry"), NoChangeLog]
[Index(nameof(EntryId))]
public class JobQueueLogEntry : TableEntity
{
    [Key, AutoIncrement]
    [Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    /// <summary>La entrada (sin clave foránea: el registro queda cuando la de un solo uso se borra).</summary>
    [Field("entry_id"), Caption("Job Queue Entry Id")]
    public Guid EntryId { get; set; }

    [MaxLength(250)]
    [Field("job"), Caption("Job")]
    public string Job { get; set; } = string.Empty;

    [MaxLength(250)]
    [Field("description"), Caption("Description")]
    public string? Description { get; set; }

    [MaxLength(30)]
    [Field("company"), Caption("Company")]
    public string? Company { get; set; }

    [Field("status"), Caption("Status")]
    public JobQueueLogStatus Status { get; set; }

    [Field("started_at"), Caption("Started At")]
    public DateTimeOffset StartedAt { get; set; }

    [Field("ended_at"), Caption("Ended At")]
    public DateTimeOffset? EndedAt { get; set; }

    [Field("attempt"), Caption("Attempt")]
    public int Attempt { get; set; }

    [MaxLength(100)]
    [Field("user_name"), Caption("User")]
    public string? UserName { get; set; }

    [MaxLength(2048)]
    [Field("error_message"), Caption("Error Message")]
    public string? ErrorMessage { get; set; }

    [Field("error_call_stack"), Caption("Error Call Stack")]
    public string? ErrorCallStack { get; set; }

    public override void OnModify() => Guard();

    public override void OnDelete() => Guard();

    // Solo la plataforma escribe el registro; desde la interfaz no se cambia ni se borra (la retención lo hace con SQL).
    private void Guard()
    {
        if (JobQueueLogWrites.Allowed.Value) return;
        throw new PlatformException(T("Job queue log entries are written by the platform and cannot be changed."));
    }
}

/// <summary>Deja a la plataforma cerrar las líneas del registro (en el resto de casos son de solo lectura).</summary>
internal static class JobQueueLogWrites
{
    public static readonly AsyncLocal<bool> Allowed = new();
}

/// <summary>Una categoría de la cola: dos entradas de la misma categoría nunca corren a la vez.</summary>
[Table("job_queue_category", DataPerCompany = false), Caption("Job Queue Category")]
public class JobQueueCategory : TableEntity
{
    [Key, MaxLength(20), NotBlank]
    [Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("description"), Caption("Description")]
    public string? Description { get; set; }

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(Code) && Code.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(Code, "^[A-Z0-9][A-Z0-9-]{0,19}$"))
            throw new FieldValidationException(fieldName, T("A category is upper-case letters, digits and hyphens."));
    }
}

/// <summary>
/// Un job declarado por una extensión instalada en el entorno (tabla virtual sobre el modelo): lo que se elige en el campo
/// *Job* de una entrada.
/// </summary>
[Table("job_definition", Type = TableType.Virtual), Caption("Job")]
public class JobDefinition : TableEntity
{
    [Key, MaxLength(250)]
    [Field("id"), Caption("Job")]
    public string Id { get; set; } = string.Empty;

    [MaxLength(250)]
    [Field("caption"), Caption("Caption")]
    public string Caption { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("extension"), Caption("Extension")]
    public string ExtensionId { get; set; } = string.Empty;

    [Field("per_company"), Caption("Per Company")]
    public bool PerCompany { get; set; }

    [MaxLength(100)]
    [Field("cron"), Caption("Default Cron")]
    public string? Cron { get; set; }

    [MaxLength(500)]
    [Field("parameters"), Caption("Parameters")]
    public string? Parameters { get; set; }
}
