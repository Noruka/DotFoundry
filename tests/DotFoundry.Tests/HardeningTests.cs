using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Robustness against extension code: a subscriber that feeds back into itself, an install step that fails on install,
/// on company creation or on startup, and an unexpected error in an action.
/// </summary>
public class HardeningLoopTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task An_after_subscriber_that_always_modifies_the_row_stops_with_DF0380()
    {
        pg.SkipIfUnavailable();
        var ext = DynamicAssembly.Compile("hd.loop", """
            namespace HdLoop;
            [Table("hd_counter"), Caption("Counter")]
            public class Counter : TableEntity
            {
                [Key, MaxLength(10)] [Field("code")] public string Code { get; set; } = "";
                [Field("n")] public int N { get; set; }
                [MaxLength(20)] [Field("note")] public string Note { get; set; } = "";
            }
            public class Loop
            {
                public static int Calls;
                [DotFoundry.Events.EventSubscriber<Counter>(DotFoundry.Events.TableEvent.OnAfterModify)]
                public void Touch(Counter c) { Calls++; c.N++; }
            }
            """, "HdLoop");
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow), ext);
        var registry = await PlatformServices.StartAsync(provider);
        await using var session = PlatformServices.Session(provider, registry.Default, PostgresFixture.Company);
        var factory = session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        var type = ext.GetType("HdLoop.Counter")!;
        await UnitOfWorkScope.RunAsync(factory, context =>
        {
            var row = Activator.CreateInstance(type)!;
            type.GetProperty("Code")!.SetValue(row, "A");
            context.Add(row);
            return Task.CompletedTask;
        });

        var error = await Assert.ThrowsAsync<SaveCascadeException>(() => UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var row = await context.FindAsync(type, [PostgresFixture.Company, "A"]);
            type.GetProperty("Note")!.SetValue(row, "x");
        }));
        Assert.Contains(HardeningErrors.SaveCascade, error.Message);
        Assert.Contains("hd_counter", error.Message);
        Assert.InRange((int)ext.GetType("HdLoop.Loop")!.GetField("Calls")!.GetValue(null)!, 1, EntityHooksInterceptor.MaxCascade + 1);

        // The transaction rolled back: the note was not saved.
        await using var check = await factory.CreateDbContextAsync();
        var stored = await check.FindAsync(type, [PostgresFixture.Company, "A"]);
        Assert.Equal("", type.GetProperty("Note")!.GetValue(stored));
    }
}

public class HardeningLifecycleTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static byte[] Image(string body, string v = "1.0.0") => DynamicAssembly.CompileBytes("hd.life", $$"""
        [assembly: System.Reflection.AssemblyVersion("{{v}}")]
        namespace HdLife;
        [Table("hd_thing"), Caption("Thing")]
        public class Thing : TableEntity { [Key, MaxLength(10)] [Field("code")] public string Code { get; set; } = ""; }
        [Page, Caption("Things")]
        public class ThingList : ListPage<Thing> { protected override void Build(ListBuilder<Thing> list) { list.Column(t => t.Code); } }
        public class Life : ExtensionLifecycle
        {
            {{body}}
        }
        """, "HdLife");

    [Fact]
    public async Task A_failing_install_step_leaves_the_live_model_as_it_was_and_a_failing_company_step_does_not_stop_the_host()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var provider = PlatformServices.Build(pg, clock);
        var registry = await PlatformServices.StartAsync(provider);
        var environment = registry.Default;
        await using var session = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var service = session.ServiceProvider.GetRequiredService<ExtensionPackageService>();
        var job = session.ServiceProvider.GetRequiredService<ExtensionValidationJob>();
        var models = session.ServiceProvider.GetRequiredService<IMetadataModelProvider>();

        // The install step fails; the live model does not keep the extension.
        var bad = TestPackages.Build("hd.life", "1.0.0", ("HdLife", Image("""public override System.Threading.Tasks.Task OnInstallAsync(LifecycleContext c) => throw new System.InvalidOperationException("boom");""")));
        var package = await service.UploadAsync("hd.life.1.0.0.nupkg", new MemoryStream(bad));
        await job.ValidateAsync(environment.Name, package.SystemId, CancellationToken.None);
        await Assert.ThrowsAnyAsync<Exception>(() => service.InstallAsync(package.SystemId));
        Assert.Equal(PackageStatus.Failed, (await service.ListAsync()).Single(p => p.SystemId == package.SystemId).Status);
        Assert.DoesNotContain(models.Current.Extensions, e => e.Id == "hd.life");
        Assert.DoesNotContain(models.Current.Tables, t => t.Name == "hd_thing");

        // A per-company step that fails in a new company does not stop the host from starting.
        var perCompany = TestPackages.Build("hd.life", "1.0.1", ("HdLife", Image("""public override System.Threading.Tasks.Task OnInstallPerCompanyAsync(LifecycleContext c) => c.Company == "Bad" ? throw new System.InvalidOperationException("bad company") : System.Threading.Tasks.Task.CompletedTask;""", "1.0.1")));
        var p2 = await service.UploadAsync("hd.life.1.0.1.nupkg", new MemoryStream(perCompany));
        await job.ValidateAsync(environment.Name, p2.SystemId, CancellationToken.None);
        await service.InstallAsync(p2.SystemId);
        await using (var admin = PlatformServices.Session(provider, environment, company: null))
            await Assert.ThrowsAnyAsync<Exception>(() => admin.ServiceProvider.GetRequiredService<CompanyService>().CreateAsync("Bad", "Bad Co."));

        await using var restarted = PlatformServices.Build(pg, clock);
        var again = await PlatformServices.StartAsync(restarted);
        var reloaded = again.Default;
        Assert.Contains(reloaded.Models.Current.Extensions, e => e.Id == "hd.life");
        Assert.Contains(reloaded.Issues, i => i.Contains("bad company", StringComparison.Ordinal));
        await using var after = PlatformServices.Session(restarted, reloaded, PostgresFixture.Company);
        var row = (await after.ServiceProvider.GetRequiredService<ExtensionPackageService>().ListAsync()).Single(p => p.SystemId == p2.SystemId);
        Assert.Equal(PackageStatus.Installed, row.Status);
        Assert.Contains("ERR Startup", row.Report);
    }
}

/// <summary>
/// Jobs enqueued by code: they reach the queue only if the transaction commits, carry the user who enqueued them and
/// do not run if that user no longer exists.
/// </summary>
public class HardeningJobTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private sealed class RecordingClient : Hangfire.IBackgroundJobClient
    {
        public List<Hangfire.Common.Job> Jobs { get; } = [];
        public string Create(Hangfire.Common.Job job, Hangfire.States.IState state) { Jobs.Add(job); return Jobs.Count.ToString(); }
        public bool ChangeState(string jobId, Hangfire.States.IState state, string expectedState) => true;
    }

    [Fact]
    public async Task Queued_jobs_wait_for_the_commit_and_run_as_who_queued_them()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow), typeof(Acme.Customers.Customer).Assembly, typeof(Fabrikam.Vehicles.Vehicle).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Environments.Single(e => e.Name == "production");
        await using var session = PlatformServices.Session(provider, production, "Main");
        var factory = session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        // Enqueueing creates a one-time job queue entry, in the enqueuing transaction.
        async Task<List<Runtime.JobQueue.JobQueueEntry>> OneOffs()
        {
            await using var context = await factory.CreateDbContextAsync();
            return await context.Set<Runtime.JobQueue.JobQueueEntry>().AsNoTracking().Where(e => !e.Recurring && e.Job == "fabrikam.vehicles:add-daily-mileage").ToListAsync();
        }
        var before = (await OneOffs()).Count;

        // Revertida: no deja entrada.
        await using (var unit = await UnitOfWorkScope.BeginAsync(factory))
        await using (var execution = Runtime.Extensibility.ExtensionExecution.Begin(unit.Context, session.ServiceProvider, production.Services))
            await session.ServiceProvider.GetRequiredService<DotFoundry.Jobs.IJobScheduler>().EnqueueAsync<Fabrikam.Vehicles.AddDailyMileageJob>();
        Assert.Equal(before, (await OneOffs()).Count);

        // Committed: the entry is ready, with the user who enqueued it.
        await using (var unit = await UnitOfWorkScope.BeginAsync(factory))
        {
            await using (var execution = Runtime.Extensibility.ExtensionExecution.Begin(unit.Context, session.ServiceProvider, production.Services))
                await session.ServiceProvider.GetRequiredService<DotFoundry.Jobs.IJobScheduler>().EnqueueAsync<Fabrikam.Vehicles.AddDailyMileageJob>();
            await unit.CompleteAsync();
        }
        var entries = await OneOffs();
        Assert.Equal(before + 1, entries.Count);
        var entry = entries.OrderByDescending(e => e.Id).First();
        Assert.Equal(Runtime.JobQueue.JobQueueStatus.Ready, entry.Status);
        Assert.Equal(DevelopmentUser.Id, entry.UserId);
        Assert.Equal("Main", entry.Company);
    }

    [Fact]
    public async Task A_job_queued_by_someone_who_no_longer_exists_does_not_run()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow),
            services => services.AddScoped<Runtime.Security.IUserImpersonation, NobodyExists>(), typeof(Acme.Customers.Customer).Assembly, typeof(Fabrikam.Vehicles.Vehicle).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Environments.Single(e => e.Name == "production");
        await using var session = PlatformServices.Session(provider, production, "Main");
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var vehicles = production.Models.Current.FindTable(typeof(Fabrikam.Vehicles.Vehicle))!;
        var before = (await tables.ListAsync(vehicles, new Data.Querying.ListQuery())).Items.Cast<Fabrikam.Vehicles.Vehicle>().Sum(v => v.Mileage);
        await session.ServiceProvider.GetRequiredService<Runtime.Extensibility.ExtensionJobRunner>()
            .RunAsync(production.Name, "fabrikam.vehicles:add-daily-mileage", "Main", new Dictionary<string, string> { ["km"] = "50" }, Guid.NewGuid(), CancellationToken.None);
        var after = (await tables.ListAsync(vehicles, new Data.Querying.ListQuery())).Items.Cast<Fabrikam.Vehicles.Vehicle>().Sum(v => v.Mileage);
        Assert.Equal(before, after);
    }

    private sealed class NobodyExists : Runtime.Security.IUserImpersonation
    {
        public Task<bool> ImpersonateAsync(Guid userId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }
}

/// <summary><c>[Secret]</c> fields: encrypted in the column, readable in code, excluded from the API.</summary>
public class HardeningSecretTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public void Two_hosts_with_the_same_extensions_do_not_share_their_encryption()
    {
        var ext = DynamicAssembly.Compile("hd.hosts", """
            namespace HdHosts;
            [Table("hd_key"), Caption("Key")]
            public class Key : TableEntity
            {
                [Key, MaxLength(10)] [Field("code")] public string Code { get; set; } = "";
                [Secret, MaxLength(40)] [Field("value")] public string Value { get; set; } = "";
            }
            """, "HdHosts");
        var models = new MetadataModelProvider(MetadataCompiler.Compile(ext));
        // The model is built without connecting.
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql("Host=unused")
            .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, FingerprintModelCacheKeyFactory>().Options;
        object? Stored(SecretValues secrets)
        {
            using var context = new PlatformDbContext(options, models) { Secrets = secrets };
            var property = context.Model.FindEntityType(ext.GetType("HdHosts.Key")!)!.FindProperty("Value")!;
            return property.GetValueConverter()!.ConvertToProvider("x");
        }

        Assert.Equal("dfs1:first-x", Stored(new SecretValues(value => "first-" + value, value => value)));
        Assert.Equal("dfs1:second-x", Stored(new SecretValues(value => "second-" + value, value => value)));
    }

    [Fact]
    public async Task A_secret_is_encrypted_in_its_column_and_read_back_in_clear()
    {
        pg.SkipIfUnavailable();
        var ext = DynamicAssembly.Compile("hd.secret", """
            namespace HdSecret;
            [Table("hd_mailbox"), Caption("Mailbox")]
            public class Mailbox : TableEntity
            {
                [Key, MaxLength(10)] [Field("code")] public string Code { get; set; } = "";
                [Secret, MaxLength(40)] [Field("password")] public string Password { get; set; } = "";
            }
            """, "HdSecret");
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow), ext);
        var registry = await PlatformServices.StartAsync(provider);
        await using var session = PlatformServices.Session(provider, registry.Default, PostgresFixture.Company);
        var factory = session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        var type = ext.GetType("HdSecret.Mailbox")!;
        var field = registry.Default.Models.Current.FindTable(type)!.Field("Password");
        Assert.True(field.IsSecret);
        Assert.Equal(DotFoundry.Pages.FieldControl.Password, FieldControls.Default(field));
        await UnitOfWorkScope.RunAsync(factory, context =>
        {
            var row = Activator.CreateInstance(type)!;
            type.GetProperty("Code")!.SetValue(row, "M1");
            type.GetProperty("Password")!.SetValue(row, "s3cret-value");
            context.Add(row);
            return Task.CompletedTask;
        });

        await using var check = await factory.CreateDbContextAsync();
        var raw = await check.Database.SqlQueryRaw<string>("select password as \"Value\" from hd_secret.hd_mailbox where code = 'M1'").SingleAsync();
        Assert.StartsWith(SecretValues.Prefix, raw);
        Assert.DoesNotContain("s3cret", raw);
        var stored = await check.FindAsync(type, [PostgresFixture.Company, "M1"]);
        Assert.Equal("s3cret-value", type.GetProperty("Password")!.GetValue(stored));
    }
}
