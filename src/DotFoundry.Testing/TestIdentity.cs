using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Runtime.Security;
using DotFoundry.Security;

namespace DotFoundry.Testing;

/// <summary>Who acts in a test session: their user and effective permissions.</summary>
internal sealed record TestIdentity(ICurrentUser User, IPermissions Permissions)
{
    /// <summary>What the platform itself runs (install, create companies, jobs): no limits.</summary>
    public static readonly TestIdentity Platform = new(new DotFoundry.Runtime.DevelopmentUser(), AllowAllPermissions.Instance);

    public static TestIdentity For(string userCode, IPermissions? permissions) => new(new TestUser(userCode), permissions ?? AllowAllPermissions.Instance);
}

/// <summary>
/// What a scope's container reads to resolve <see cref="ICurrentUser"/> and <see cref="IPermissions"/>.
/// </summary>
internal sealed class TestIdentityHolder
{
    public TestIdentity Identity { get; set; } = TestIdentity.Platform;
}

/// <summary>
/// A signed-in test user: their code (<c>%me</c>, <c>[UserCode]</c> fields) and a stable id derived from it, so the
/// same code is the same user in every session of the test.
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

/// <summary>A job the code enqueued or scheduled with <see cref="IJobScheduler"/> during the test.</summary>
public sealed record ScheduledJob(Type JobType, IReadOnlyDictionary<string, string> Parameters, string? Company, TimeSpan? Delay);

/// <summary>
/// The test environment's <see cref="IJobScheduler"/>: records what is enqueued instead of sending it to Hangfire, so
/// the test can check it and, if it wants, run it with <see cref="TestSession.RunJobAsync{TJob}"/>.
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
