using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Api;
using DotFoundry.Runtime.Debugging;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.JobQueue;
using DotFoundry.Security;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Active sessions: what identifies each one, and closing them. A closed job run or API call stops even if its code ignores
/// the cancellation token, saves nothing and is not repeated; closing needs its own permission and stays in its environment.
/// </summary>
public class ActiveSessionTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly Assembly Package = DynamicAssembly.Compile("t.ses", """
        namespace TSes;
        using System.Linq;
        using System.Threading;
        using System.Threading.Tasks;
        using DotFoundry.Jobs;

        public static class Gate
        {
            public static TaskCompletionSource Entered = new();
            public static TaskCompletionSource Go = new();
        }

        [Table("ses_item")]
        public class SesItem : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
        }

        [Page, DotFoundry.Pages.ApiPage(Publisher = "acme", Group = "ses", EntityName = "item", EntitySetName = "items")]
        public class SesItemApi : DotFoundry.Pages.ApiPage<SesItem>
        {
            protected override void Build(DotFoundry.Pages.ApiBuilder<SesItem> api) => api.Field(i => i.No);

            [DotFoundry.Pages.PageAction("Wait"), DotFoundry.Pages.ServiceEnabled]
            public void Wait(SesItem item, IDataContext data)
            {
                data.Add(new SesItem { No = "FROM-API" });
                Gate.Entered.TrySetResult();
                data.Query<SesItem>().Where(i => i.No == "LOCKED").ForUpdate().ToList();
            }
        }

        // It never looks at its token: only the platform can stop it.
        [Job("stubborn", MaxAttempts = 3)]
        public sealed class StubbornJob : IJob
        {
            public async Task RunAsync(JobContext context)
            {
                context.Data.Add(new SesItem { No = "FROM-JOB" });
                Gate.Entered.TrySetResult();
                await Gate.Go.Task;
            }
        }

        [Job("polite", MaxAttempts = 3)]
        public sealed class PoliteJob : IJob
        {
            public async Task RunAsync(JobContext context)
            {
                Gate.Entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, context.CancellationToken);
            }
        }
        """, "TSes");

    private static TaskCompletionSource Gate(string name) => (TaskCompletionSource)Package.GetType("TSes.Gate")!.GetField(name)!.GetValue(null)!;

    private async Task<(ServiceProvider Provider, EnvironmentRuntime Environment)> StartAsync(Action<IServiceCollection>? configure = null)
    {
        foreach (var gate in new[] { "Entered", "Go" })
            Package.GetType("TSes.Gate")!.GetField(gate)!.SetValue(null, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var provider = PlatformServices.Build(pg, TimeProvider.System, services => { services.AddDotFoundryDebugging(); configure?.Invoke(services); }, Package);
        var environment = (await PlatformServices.StartAsync(provider)).Default;
        await using var db = await ContextAsync(provider, environment);
        await db.Database.ExecuteSqlRawAsync("delete from t_ses.ses_item; delete from dotfoundry.job_queue_entry; delete from dotfoundry.api_idempotency_key");
        return (provider, environment);
    }

    private static async Task<PlatformDbContext> ContextAsync(ServiceProvider provider, EnvironmentRuntime environment)
        => await PlatformServices.Session(provider, environment, null).ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();

    private static async Task<int> CountAsync(ServiceProvider provider, EnvironmentRuntime environment, string no)
    {
        await using var db = await ContextAsync(provider, environment);
        return await db.Database.SqlQueryRaw<int>("select count(*)::int as \"Value\" from t_ses.ses_item where no = {0}", no).SingleAsync();
    }

    private static Task<T> Soon<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(8));

    private static async Task<IReadOnlyList<ActiveSession>> ListAsync(IServiceProvider services, EnvironmentRuntime environment)
        => [.. (await services.GetRequiredService<TableService>().ListAsync(environment.Models.Current.FindTable(typeof(ActiveSession))!, new Data.Querying.ListQuery())).Items.Cast<ActiveSession>()];

    [Theory]
    [InlineData("StubbornJob")]
    [InlineData("PoliteJob")]
    public async Task A_closed_job_run_saves_nothing_and_is_not_retried(string job)
    {
        pg.SkipIfUnavailable();
        var (provider, environment) = await StartAsync();
        await using var _ = provider;
        await using var admin = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        Guid id;
        await using (var unit = await UnitOfWorkScope.BeginAsync(admin.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>()))
        {
            var queue = new JobQueueService(unit.Context, admin.ServiceProvider);
            id = await (Task<Guid>)typeof(JobQueueService).GetMethod(nameof(JobQueueService.CreateAsync))!.MakeGenericMethod(Package.GetType("TSes." + job)!)
                .Invoke(queue, [new JobQueueEntryOptions { Description = "Long run" }, CancellationToken.None])!;
            await unit.CompleteAsync();
        }
        var run = provider.GetRequiredService<JobQueueDispatcher>().RunAsync(environment, inline: true);
        await Gate("Entered").Task.WaitAsync(TimeSpan.FromSeconds(30));

        var session = Assert.Single(await ListAsync(admin.ServiceProvider, environment));
        Assert.Equal((ExecutionKind.Job, "Long run", (Guid?)id, PostgresFixture.Company, ActiveSessionStatus.Active),
            (session.Kind, session.Description, session.JobQueueEntryId, session.Company, session.Status));
        Assert.StartsWith("t.ses:", session.Job);

        var control = admin.ServiceProvider.GetRequiredService<SessionControl>();
        Assert.Equal(1, control.Close([session.SessionId]));
        if (job == "StubbornJob")
        {
            // Its code is still waiting: the session says so, and closing it again does nothing.
            Assert.Equal(ActiveSessionStatus.Closing, Assert.Single(await ListAsync(admin.ServiceProvider, environment)).Status);
            Assert.Equal(0, control.Close([session.SessionId]));
            Gate("Go").SetResult();
        }
        await Soon(run);

        Assert.Empty(await ListAsync(admin.ServiceProvider, environment));
        Assert.Equal(0, await CountAsync(provider, environment, "FROM-JOB"));
        await using var db = await ContextAsync(provider, environment);
        db.CurrentCompany = null;
        var entry = await db.Set<JobQueueEntry>().AsNoTracking().SingleAsync(e => e.Id == id);
        Assert.Equal((JobQueueStatus.Error, 1), (entry.Status, entry.AttemptCount));
        Assert.Contains(SessionErrors.Closed, entry.LastError);
        var log = await db.Set<JobQueueLogEntry>().AsNoTracking().SingleAsync(l => l.EntryId == id);
        Assert.Equal(JobQueueLogStatus.Error, log.Status);
        Assert.Contains(admin.ServiceProvider.GetRequiredService<ICurrentUser>().DisplayName, log.ErrorMessage);
    }

    [Fact]
    public async Task A_closed_api_call_stops_its_query_answers_403_and_releases_its_idempotency_key()
    {
        pg.SkipIfUnavailable();
        var (provider, environment) = await StartAsync();
        await using var _ = provider;
        var companies = await SendAsync(provider, "GET", "companies");
        var main = companies.Json.GetProperty("value").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "Main");
        var set = $"companies({main.GetProperty("id").GetString()})/items";
        var id = (await SendAsync(provider, "POST", set, new { no = "LOCKED" })).Json.GetProperty("id").GetString();

        await using var holder = await ContextAsync(provider, environment);
        await using var transaction = await holder.Database.BeginTransactionAsync();
        await holder.Database.ExecuteSqlRawAsync("select 1 from t_ses.ses_item for update");
        // The action waits for the lock without a token, on a blocked thread.
        var call = Task.Run(() => SendAsync(provider, "POST", $"{set}({id})/DotFoundry.wait", idempotencyKey: "closed-1"));
        await Gate("Entered").Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(300);

        await using var admin = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var session = Assert.Single(await ListAsync(admin.ServiceProvider, environment), s => s.Kind == ExecutionKind.Api && s.Description.EndsWith(".wait", StringComparison.Ordinal));
        Assert.Equal("Main", session.Company);
        Assert.Equal(1, admin.ServiceProvider.GetRequiredService<SessionControl>().CloseAllOf(session.UserId));
        // Well before the lock timeout (10 s): the command was cancelled on the server.
        var answer = await Soon(call);
        Assert.Equal(403, answer.Status);
        Assert.Equal("SessionClosed", answer.Json.GetProperty("error").GetProperty("code").GetString());
        await transaction.RollbackAsync();

        Assert.Equal(0, await CountAsync(provider, environment, "FROM-API"));
        var again = await SendAsync(provider, "POST", $"{set}({id})/DotFoundry.wait", idempotencyKey: "closed-1");
        Assert.Equal(204, again.Status);
    }

    [Fact]
    public async Task Closing_skips_the_own_session_and_other_users_and_environments()
    {
        pg.SkipIfUnavailable();
        var (provider, environment) = await StartAsync();
        await using var _ = provider;
        var registry = provider.GetRequiredService<SessionRegistry>();
        var other = provider.GetRequiredService<EnvironmentRegistry>().ControlPlane;
        await using var admin = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var user = admin.ServiceProvider.GetRequiredService<ICurrentUser>();
        ExecutionOrigin Open(EnvironmentRuntime where, Guid id)
        {
            var origin = new ExecutionOrigin();
            origin.BeginUi(registry, where, new Person(id), "Browser", TimeProvider.System);
            return origin;
        }
        var own = admin.ServiceProvider.GetRequiredService<ExecutionOrigin>();
        own.BeginUi(registry, environment, user, "Browser", TimeProvider.System);
        var tab = Open(environment, user.UserId);
        var elsewhere = Open(other, user.UserId);
        var somebody = Open(environment, Guid.NewGuid());

        var control = admin.ServiceProvider.GetRequiredService<SessionControl>();
        Assert.Contains(SessionErrors.OwnSession, Assert.Throws<PlatformException>(() => control.Close([own.SessionId, tab.SessionId])).Message);
        Assert.Equal(0, control.Close([elsewhere.SessionId]));
        Assert.Equal(0, control.CloseAllOf(Guid.Empty));
        Assert.Equal(1, control.CloseAllOf(user.UserId));
        Assert.True(tab.Closed.IsCancellationRequested);
        Assert.False(own.Closed.IsCancellationRequested || elsewhere.Closed.IsCancellationRequested || somebody.Closed.IsCancellationRequested);
        Assert.Single(await ListAsync(admin.ServiceProvider, environment), s => s.Own);
    }

    [Fact]
    public async Task Seeing_the_sessions_is_not_enough_to_close_them()
    {
        pg.SkipIfUnavailable();
        var (provider, environment) = await StartAsync(services => services.AddScoped<IPermissions>(_ => new ReadOnly()));
        await using var _ = provider;
        var origin = new ExecutionOrigin();
        origin.BeginUi(provider.GetRequiredService<SessionRegistry>(), environment, new Person(Guid.NewGuid()), "Browser", TimeProvider.System);
        await using var reader = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var control = reader.ServiceProvider.GetRequiredService<SessionControl>();
        Assert.Throws<PermissionDeniedException>(() => control.Close([origin.SessionId]));
        Assert.Throws<PermissionDeniedException>(() => control.CloseAllOf(origin.Info!.UserId));
        Assert.False(origin.Closed.IsCancellationRequested);
    }

    private sealed class Person(Guid id) : ICurrentUser
    {
        public Guid UserId => id;
        public string DisplayName => "Person";
        public string? UserCode => null;
        public IReadOnlyCollection<string> Roles => [];
        public System.Security.Claims.ClaimsPrincipal Principal { get; } = new();
    }

    private sealed class ReadOnly : IPermissions
    {
        public bool IsSuper => false;
        public bool Can(Type table, TablePermission permission) => permission == TablePermission.Read;
        public bool CanRun(Type page) => true;
        public void RequireRun(Type page) { }
        public void Require(Type table, TablePermission permission)
        {
            if (!Can(table, permission)) throw new PermissionDeniedException(table.Name);
        }
    }

    private sealed record Response(int Status, string Text)
    {
        public JsonElement Json => JsonDocument.Parse(Text).RootElement;
    }

    private static async Task<Response> SendAsync(ServiceProvider provider, string method, string path, object? body = null, string? idempotencyKey = null)
    {
        await using var scope = provider.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider, TraceIdentifier = Guid.NewGuid().ToString("N") };
        http.Request.Method = method;
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("erp.test");
        http.Request.Path = $"/default/production/api/acme/ses/v1.0/{path}";
        if (body is not null)
        {
            http.Request.ContentType = "application/json";
            http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body)));
        }
        if (idempotencyKey is not null) http.Request.Headers[ApiIdempotency.Header] = idempotencyKey;
        var output = new MemoryStream();
        http.Response.Body = output;
        await scope.ServiceProvider.GetRequiredService<ApiService>().HandleAsync(http, "default", "production", "acme", "ses", "v1.0", path);
        scope.ServiceProvider.GetRequiredService<ExecutionOrigin>().End();
        return new Response(http.Response.StatusCode, Encoding.UTF8.GetString(output.ToArray()));
    }
}
