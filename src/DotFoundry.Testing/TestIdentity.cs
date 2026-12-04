using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Runtime.Security;
using DotFoundry.Security;

namespace DotFoundry.Testing;

/// <summary>Quién actúa en una sesión de prueba: su usuario y sus permisos efectivos.</summary>
internal sealed record TestIdentity(ICurrentUser User, IPermissions Permissions)
{
    /// <summary>Lo que corre la propia plataforma (instalar, crear empresas, jobs): sin límites.</summary>
    public static readonly TestIdentity Platform = new(new DotFoundry.Runtime.DevelopmentUser(), AllowAllPermissions.Instance);

    public static TestIdentity For(string userCode, IPermissions? permissions) => new(new TestUser(userCode), permissions ?? AllowAllPermissions.Instance);
}

/// <summary>Lo que lee el contenedor de un ámbito para resolver <see cref="ICurrentUser"/> e <see cref="IPermissions"/>.</summary>
internal sealed class TestIdentityHolder
{
    public TestIdentity Identity { get; set; } = TestIdentity.Platform;
}

/// <summary>
/// Un usuario de prueba con sesión: su código (<c>%me</c>, campos <c>[UserCode]</c>) y un id estable derivado de él, así
/// que el mismo código es el mismo usuario en todas las sesiones de la prueba.
/// </summary>
public sealed class TestUser : ICurrentUser
{
    public TestUser(string userCode)
    {
        UserCode = userCode.ToUpperInvariant();
        UserId = new Guid(MD5.HashData(Encoding.UTF8.GetBytes("dotfoundry-test-user:" + UserCode)));
        Principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, UserId.ToString()), new Claim(ClaimTypes.Name, UserCode)], "Test"));
    }

    public Guid UserId { get; }
    public string DisplayName => UserCode!;
    public ClaimsPrincipal Principal { get; }
    public IReadOnlyCollection<string> Roles => [];
    public string? UserCode { get; }
}

/// <summary>Un job que el código encoló o programó con <see cref="IJobScheduler"/> durante la prueba.</summary>
public sealed record ScheduledJob(Type JobType, IReadOnlyDictionary<string, string> Parameters, string? Company, TimeSpan? Delay);

/// <summary>
/// El <see cref="IJobScheduler"/> del entorno de prueba: anota lo que se encola en vez de mandarlo a Hangfire, para que
/// la prueba lo compruebe y, si quiere, lo ejecute con <see cref="TestSession.RunJobAsync{TJob}"/>.
/// </summary>
public sealed class TestJobScheduler
{
    private readonly List<ScheduledJob> _jobs = [];
    private readonly Lock _gate = new();

    public IReadOnlyList<ScheduledJob> Scheduled
    {
        get { lock (_gate) return [.. _jobs]; }
    }

    public void Clear()
    {
        lock (_gate) _jobs.Clear();
    }

    internal IJobScheduler For(string? sessionCompany) => new Scheduler(this, sessionCompany);

    private void Add(ScheduledJob job)
    {
        lock (_gate) _jobs.Add(job);
    }

    private sealed class Scheduler(TestJobScheduler owner, string? sessionCompany) : IJobScheduler
    {
        public Task EnqueueAsync<TJob>(IReadOnlyDictionary<string, string>? parameters = null, string? company = null, CancellationToken cancellationToken = default) where TJob : IJob
        {
            owner.Add(new ScheduledJob(typeof(TJob), parameters ?? new Dictionary<string, string>(), company ?? sessionCompany, null));
            return Task.CompletedTask;
        }

        public Task ScheduleAsync<TJob>(TimeSpan delay, IReadOnlyDictionary<string, string>? parameters = null, string? company = null, CancellationToken cancellationToken = default) where TJob : IJob
        {
            owner.Add(new ScheduledJob(typeof(TJob), parameters ?? new Dictionary<string, string>(), company ?? sessionCompany, delay));
            return Task.CompletedTask;
        }
    }
}
