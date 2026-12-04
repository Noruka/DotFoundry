using DotFoundry.Extensions;
using DotFoundry.Tables;

namespace DotFoundry.Jobs;

/// <summary>
/// Declara una clase <see cref="IJob"/> como job de la cola de trabajos. La cola es una tabla del entorno (*Job Queue
/// Entries*, 03/12/2026) que el administrador gestiona: con <see cref="Cron"/>, al instalar la extensión se crea una entrada
/// programada (una por empresa si es <see cref="PerCompany"/>) que después manda el administrador (una actualización con otro
/// cron no la pisa; al desinstalar queda en espera). Sin él, solo corre cuando alguien crea una entrada, desde su página, con
/// <see cref="IJobQueue"/> o con <see cref="IJobScheduler"/>. La clase se crea por inyección de dependencias y corre en su
/// propia transacción, en el entorno donde está instalada la extensión.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class JobAttribute(string name) : Attribute
{
    /// <summary>Nombre único dentro de la extensión (letras, números, guiones); forma el id del job en la cola.</summary>
    public string Name { get; } = name;

    /// <summary>Texto que se muestra en el panel de jobs.</summary>
    public string? Caption { get; init; }

    /// <summary>
    /// Expresión cron de cinco campos (<c>0 2 * * *</c> = cada día a las 2:00 UTC): la programación de la entrada que se crea
    /// al instalar la extensión. Es solo el valor inicial: el administrador la cambia en la entrada.
    /// </summary>
    public string? Cron { get; init; }

    /// <summary>Si corre una vez por cada empresa del entorno (por defecto) o una vez por entorno, sin empresa.</summary>
    public bool PerCompany { get; init; } = true;

    /// <summary>
    /// Minutos que puede durar una ejecución (por defecto 60): pasado ese tiempo se cancela su token y, si no termina, se
    /// revierte y queda fallida (<c>DF0386</c>). Valor inicial de las entradas nuevas de la cola; 0 = sin límite.
    /// </summary>
    public int TimeoutMinutes { get; init; } = 60;

    /// <summary>Intentos de cada ejecución antes de quedar en error (por defecto 1: sin reintentos). Valor inicial de las entradas nuevas.</summary>
    public int MaxAttempts { get; init; } = 1;

    /// <summary>Segundos entre un intento fallido y el siguiente (por defecto 60). Valor inicial de las entradas nuevas.</summary>
    public int RerunDelaySeconds { get; init; } = 60;

    /// <summary>
    /// Categoría de la cola (mayúsculas, cifras y guiones, hasta 20): dos entradas de la misma categoría nunca corren a la
    /// vez. Valor inicial de las entradas nuevas; la categoría se crea si no existe.
    /// </summary>
    public string? Category { get; init; }
}

/// <summary>
/// Un parámetro que el job entiende (03/12/2026): la ficha de la entrada lo ofrece para rellenarlo y no deja ponerla
/// preparada si falta uno obligatorio. Los valores son texto, como en <see cref="JobContext.Parameters"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class JobParameterAttribute(string name) : Attribute
{
    /// <summary>Nombre del parámetro (letras, cifras, guiones y guiones bajos, hasta 50), único en el job.</summary>
    public string Name { get; } = name;

    /// <summary>Si la entrada no puede ponerse preparada sin él.</summary>
    public bool Required { get; init; }

    /// <summary>Lo que significa, para la ficha.</summary>
    public string? Description { get; init; }
}

/// <summary>Un trabajo de la cola. El método recibe el contexto y hace su trabajo; si lanza, el job queda fallido y Hangfire lo reintenta.</summary>
public interface IJob
{
    Task RunAsync(JobContext context);
}

/// <summary>Lo que recibe un job: los datos (de la empresa, si corre por empresa), quién lo lanzó, sus parámetros y el token.</summary>
public sealed class JobContext
{
    public JobContext(IDataContext data, ICurrentUser user, string? company, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken)
        : this(data, user, company, parameters, null, cancellationToken)
    {
    }

    public JobContext(IDataContext data, ICurrentUser user, string? company, IReadOnlyDictionary<string, string> parameters, JobQueueEntryInfo? entry, CancellationToken cancellationToken)
    {
        Entry = entry;
        Data = data;
        User = user;
        Company = company;
        Parameters = parameters;
        CancellationToken = cancellationToken;
    }

    /// <summary>Consultas y cambios en la transacción del job; se guardan al terminar.</summary>
    public IDataContext Data { get; }

    public ICurrentUser User { get; }

    /// <summary>La empresa sobre la que corre, o null en un job por entorno.</summary>
    public string? Company { get; }

    /// <summary>Los parámetros de la entrada (los que se encolaron o los que el administrador rellenó en ella).</summary>
    public IReadOnlyDictionary<string, string> Parameters { get; }

    public CancellationToken CancellationToken { get; }

    /// <summary>La entrada de la cola que lo ejecuta (id, descripción, intento, si es recurrente), o null si se ejecutó directamente.</summary>
    public JobQueueEntryInfo? Entry { get; }

    /// <summary>Un parámetro, o null si no se pasó.</summary>
    public string? Parameter(string name) => Parameters.GetValueOrDefault(name);
}

/// <summary>
/// Encola jobs desde el código de negocio (una acción que lanza un proceso largo). Se recibe por inyección. Cada llamada crea
/// una entrada de un solo uso en la cola de trabajos del entorno, preparada para ahora o pasado el tiempo, que corre como quien
/// la encola y se borra al terminar bien (03/12/2026); para programar o elegir intentos y categoría, <see cref="IJobQueue"/>.
/// </summary>
public interface IJobScheduler
{
    /// <summary>Ejecuta el job cuanto antes, en el entorno actual y en <paramref name="company"/> (por defecto, la de la sesión).</summary>
    Task EnqueueAsync<TJob>(IReadOnlyDictionary<string, string>? parameters = null, string? company = null, CancellationToken cancellationToken = default) where TJob : IJob;

    /// <summary>Ejecuta el job pasado un tiempo.</summary>
    Task ScheduleAsync<TJob>(TimeSpan delay, IReadOnlyDictionary<string, string>? parameters = null, string? company = null, CancellationToken cancellationToken = default) where TJob : IJob;
}

/// <summary>La entrada de la cola que ejecuta un job: su id, su descripción, el intento (desde 1) y si es recurrente.</summary>
public sealed record JobQueueEntryInfo(Guid Id, string Description, int Attempt, bool Recurring);

/// <summary>Días de la semana en que puede correr una entrada recurrente.</summary>
[Flags]
public enum JobQueueDays
{
    None = 0,
    Monday = 1,
    Tuesday = 2,
    Wednesday = 4,
    Thursday = 8,
    Friday = 16,
    Saturday = 32,
    Sunday = 64,
    Weekdays = Monday | Tuesday | Wednesday | Thursday | Friday,
    All = Weekdays | Saturday | Sunday,
}

/// <summary>
/// Una entrada nueva de la cola creada desde el código (<see cref="IJobQueue.CreateAsync{TJob}"/>). Sin recurrencia corre una
/// vez (en <see cref="EarliestStartAt"/> o enseguida) y se borra al acabar bien. Con <see cref="Recurring"/>, corre los
/// <see cref="Days"/> entre <see cref="StartingTime"/> y <see cref="EndingTime"/>, cada <see cref="MinutesBetweenRuns"/>
/// (0: una vez al día a <see cref="StartingTime"/>), o según <see cref="Cron"/> si se da. Las horas son de
/// <see cref="TimeZone"/> (IANA; vacío: la del entorno). Lo que no se da toma el valor de <c>[Job]</c>.
/// </summary>
public sealed class JobQueueEntryOptions
{
    public string? Description { get; init; }

    /// <summary>La empresa en un job por empresa (por defecto, la de la sesión); se ignora en uno por entorno.</summary>
    public string? Company { get; init; }

    public IReadOnlyDictionary<string, string>? Parameters { get; init; }

    public bool Recurring { get; init; }

    public JobQueueDays Days { get; init; } = JobQueueDays.All;

    public TimeOnly? StartingTime { get; init; }

    public TimeOnly? EndingTime { get; init; }

    public int MinutesBetweenRuns { get; init; }

    /// <summary>Expresión cron de cinco campos; si se da, manda sobre días, ventana y minutos.</summary>
    public string? Cron { get; init; }

    public string? TimeZone { get; init; }

    public DateTimeOffset? EarliestStartAt { get; init; }

    public DateTimeOffset? ExpiresAt { get; init; }

    public int? MaxAttempts { get; init; }

    public int? RerunDelaySeconds { get; init; }

    public int? TimeoutMinutes { get; init; }

    public string? Category { get; init; }

    /// <summary>Si nace en espera (el administrador la pondrá preparada) en vez de preparada.</summary>
    public bool OnHold { get; init; }
}

/// <summary>
/// La cola de trabajos del entorno para el código de una extensión (03/12/2026): crear entradas y cambiarles el estado, como
/// las acciones de su página. Se recibe por inyección. Lo que se hace va en la transacción de quien llama.
/// </summary>
public interface IJobQueue
{
    /// <summary>Crea una entrada del job, preparada (o en espera con <see cref="JobQueueEntryOptions.OnHold"/>); devuelve su id.</summary>
    Task<Guid> CreateAsync<TJob>(JobQueueEntryOptions options, CancellationToken cancellationToken = default) where TJob : IJob;

    /// <summary>La pone preparada: calcula la próxima ejecución y pone a cero los intentos.</summary>
    Task SetReadyAsync(Guid entryId, CancellationToken cancellationToken = default);

    /// <summary>La pone en espera: no corre hasta que alguien la vuelva a poner preparada.</summary>
    Task SetOnHoldAsync(Guid entryId, CancellationToken cancellationToken = default);

    /// <summary>La ejecuta una vez enseguida, sin cambiar su programación.</summary>
    Task RunNowAsync(Guid entryId, CancellationToken cancellationToken = default);
}

/// <summary>Una entrada de la cola empieza a ejecutarse (antes del job, en su propia transacción).</summary>
public sealed record JobQueueEntryStarting(Guid EntryId, string Job, string? Company, int Attempt) : DotFoundry.Events.IIntegrationEvent;

/// <summary>Una entrada de la cola terminó bien.</summary>
public sealed record JobQueueEntryFinished(Guid EntryId, string Job, string? Company, int Attempt, TimeSpan Duration) : DotFoundry.Events.IIntegrationEvent;

/// <summary>Una entrada de la cola falló; <see cref="WillRetry"/> si le quedan intentos.</summary>
public sealed record JobQueueEntryFailed(Guid EntryId, string Job, string? Company, int Attempt, string Error, bool WillRetry) : DotFoundry.Events.IIntegrationEvent;
