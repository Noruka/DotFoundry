using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Jobs;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.JobQueue;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Cola de trabajos configurable (03/12/2026, plan «cola de trabajos»): cálculo de la próxima ejecución (días, ventana que
/// cruza la medianoche, minutos, cron, cambios de hora de Madrid, inicio y caducidad), errores del compilador, siembra por
/// empresa, el despachador (categorías exclusivas, dos a la vez), reintentos, entradas de un solo uso, el vigilante de las
/// colgadas, la desinstalación, los eventos, <see cref="IJobQueue"/> desde un job y la retención del registro.
/// </summary>
public class JobQueueTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly Assembly Package = DynamicAssembly.Compile("t.jobs", """
        namespace TJobs;
        using System.Collections.Concurrent;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using DotFoundry.Events;
        using DotFoundry.Jobs;

        public static class Recorder
        {
            public static readonly ConcurrentQueue<string> Lines = new();
            public static int FailuresLeft;
        }

        [Job("flaky", MaxAttempts = 3, RerunDelaySeconds = 30)]
        public sealed class FlakyJob : IJob
        {
            public Task RunAsync(JobContext context)
            {
                Recorder.Lines.Enqueue($"flaky {context.Company} {context.Entry?.Attempt}");
                if (Interlocked.Decrement(ref Recorder.FailuresLeft) >= 0)
                    throw new InvalidOperationException("Not yet.");
                return Task.CompletedTask;
            }
        }

        [Job("needs-code"), JobParameter("code", Required = true, Description = "The code to record.")]
        public sealed class NeedsCodeJob : IJob
        {
            public Task RunAsync(JobContext context)
            {
                Recorder.Lines.Enqueue($"code {context.Parameter("code")}");
                return Task.CompletedTask;
            }
        }

        [Job("nightly", Cron = "0 3 * * *")]
        public sealed class NightlyJob : IJob
        {
            public Task RunAsync(JobContext context) => Task.CompletedTask;
        }

        [Job("global", Cron = "*/5 * * * *", PerCompany = false)]
        public sealed class GlobalJob : IJob
        {
            public Task RunAsync(JobContext context) => Task.CompletedTask;
        }

        [Job("posting", Category = "POSTING")]
        public sealed class PostingJob : IJob
        {
            public Task RunAsync(JobContext context)
            {
                Recorder.Lines.Enqueue($"posting {context.Entry?.Description}");
                return Task.CompletedTask;
            }
        }

        [Job("spawner")]
        public sealed class SpawnerJob(IJobQueue queue) : IJob
        {
            public async Task RunAsync(JobContext context)
            {
                await queue.CreateAsync<NeedsCodeJob>(new JobQueueEntryOptions
                {
                    Description = "Spawned", Parameters = new Dictionary<string, string> { ["code"] = "S-1" },
                }, context.CancellationToken);
            }
        }

        public class QueueEvents
        {
            [EventSubscriber]
            public void Starting(JobQueueEntryStarting e) => Recorder.Lines.Enqueue($"starting {e.Job} {e.Attempt}");

            [EventSubscriber]
            public void Finished(JobQueueEntryFinished e) => Recorder.Lines.Enqueue($"finished {e.Job} {e.Attempt}");

            [EventSubscriber]
            public void Failed(JobQueueEntryFailed e) => Recorder.Lines.Enqueue($"failed {e.Job} {e.Attempt} {e.WillRetry}");
        }
        """, "TJobs");

    private static ConcurrentQueue<string> Lines => (ConcurrentQueue<string>)Package.GetType("TJobs.Recorder")!.GetField("Lines")!.GetValue(null)!;

    private static void FailTimes(int times) => Package.GetType("TJobs.Recorder")!.GetField("FailuresLeft")!.SetValue(null, times);

    // --- Próxima ejecución ----------------------------------------------------------------------------------------------

    private static readonly TimeZoneInfo Madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");

    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute = 0) => new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void Next_run_with_days_takes_the_starting_time_of_the_next_marked_day()
    {
        // Lunes 7/12/2026 a las 10:00 UTC; solo los miércoles a las 08:00.
        var entry = new JobQueueEntry { Recurring = true, RunOn = JobQueueDays.Wednesday, StartingTime = new TimeOnly(8, 0) };
        Assert.Equal(Utc(2026, 12, 9, 8), NextRunCalculator.Next(entry, Utc(2026, 12, 7, 10), TimeZoneInfo.Utc));
        // El mismo miércoles antes de la hora: ese día; justo a la hora, el siguiente miércoles.
        Assert.Equal(Utc(2026, 12, 9, 8), NextRunCalculator.Next(entry, Utc(2026, 12, 9, 7), TimeZoneInfo.Utc));
        Assert.Equal(Utc(2026, 12, 16, 8), NextRunCalculator.Next(entry, Utc(2026, 12, 9, 8), TimeZoneInfo.Utc));
    }

    [Fact]
    public void Next_run_with_minutes_stays_inside_a_window_that_crosses_midnight()
    {
        // De 22:00 a 02:00, cada 60 minutos, solo la noche del viernes al sábado.
        var entry = new JobQueueEntry
        {
            Recurring = true, RunOn = JobQueueDays.Friday, StartingTime = new TimeOnly(22, 0), EndingTime = new TimeOnly(2, 0), MinutesBetweenRuns = 60,
        };
        // Viernes 11/12/2026 23:00 → 00:00 del sábado (dentro de la ventana del viernes).
        Assert.Equal(Utc(2026, 12, 12, 0), NextRunCalculator.Next(entry, Utc(2026, 12, 11, 23), TimeZoneInfo.Utc));
        // Sábado 01:30 → 02:30 queda fuera: el viernes siguiente a las 22:00.
        Assert.Equal(Utc(2026, 12, 18, 22), NextRunCalculator.Next(entry, Utc(2026, 12, 12, 1, 30), TimeZoneInfo.Utc));
        // Sábado 00:30 → 01:30, todavía dentro.
        Assert.Equal(Utc(2026, 12, 12, 1, 30), NextRunCalculator.Next(entry, Utc(2026, 12, 12, 0, 30), TimeZoneInfo.Utc));
    }

    [Fact]
    public void Next_run_follows_cron_and_wall_time_across_daylight_saving_changes()
    {
        // Todos los días a las 02:30 de Madrid. El 29/3/2026 esa hora no existe (de 02:00 se pasa a 03:00).
        var daily = new JobQueueEntry { Recurring = true, RunOn = JobQueueDays.All, StartingTime = new TimeOnly(2, 30) };
        Assert.Equal(Utc(2026, 3, 29, 1), NextRunCalculator.Next(daily, Utc(2026, 3, 28, 12), Madrid));   // 03:00 CEST
        Assert.Equal(Utc(2026, 3, 30, 0, 30), NextRunCalculator.Next(daily, Utc(2026, 3, 29, 12), Madrid)); // 02:30 CEST
        // El 25/10/2026 las 02:30 pasan dos veces: la primera (CEST, +2).
        Assert.Equal(Utc(2026, 10, 25, 0, 30), NextRunCalculator.Next(daily, Utc(2026, 10, 24, 12), Madrid));

        // Cron de cinco campos en la zona: las 09:00 de Madrid son las 08:00 UTC en invierno y las 07:00 en verano.
        var cron = new JobQueueEntry { Recurring = true, Cron = "0 9 * * 1-5" };
        Assert.Equal(Utc(2026, 12, 7, 8), NextRunCalculator.Next(cron, Utc(2026, 12, 5, 12), Madrid));   // sábado → lunes
        Assert.Equal(Utc(2026, 7, 6, 7), NextRunCalculator.Next(cron, Utc(2026, 7, 4, 12), Madrid));
        Assert.Null(NextRunCalculator.Parse("0 9 * *"));
        Assert.Null(NextRunCalculator.Parse("0 0 9 * * *"));   // con segundos no
        Assert.Null(NextRunCalculator.Parse("not cron at all"));
    }

    [Fact]
    public void Next_run_respects_the_earliest_start_and_the_expiry()
    {
        var once = new JobQueueEntry { EarliestStartAt = Utc(2026, 12, 10, 9) };
        Assert.Equal(Utc(2026, 12, 10, 9), NextRunCalculator.Next(once, Utc(2026, 12, 7, 10), TimeZoneInfo.Utc));
        Assert.Equal(Utc(2026, 12, 11, 9), NextRunCalculator.Next(once, Utc(2026, 12, 11, 9), TimeZoneInfo.Utc));   // ya pasó: enseguida

        var hourly = new JobQueueEntry { Recurring = true, RunOn = JobQueueDays.All, MinutesBetweenRuns = 60, ExpiresAt = Utc(2026, 12, 7, 12) };
        Assert.Equal(Utc(2026, 12, 7, 11), NextRunCalculator.Next(hourly, Utc(2026, 12, 7, 10), TimeZoneInfo.Utc));
        Assert.Null(NextRunCalculator.Next(hourly, Utc(2026, 12, 7, 11, 30), TimeZoneInfo.Utc));

        var cronFrom = new JobQueueEntry { Recurring = true, Cron = "0 * * * *", EarliestStartAt = Utc(2026, 12, 8, 6) };
        Assert.Equal(Utc(2026, 12, 8, 6), NextRunCalculator.Next(cronFrom, Utc(2026, 12, 7, 10), TimeZoneInfo.Utc));
    }

    // --- Compilador -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("""[Job("bad"), JobParameter("1st")]""", "DF0260")]
    [InlineData("""[Job("bad"), JobParameter("code"), JobParameter("Code")]""", "DF0260")]
    [InlineData("""[Job("bad", MaxAttempts = 0)]""", "DF0261")]
    [InlineData("""[Job("bad", RerunDelaySeconds = -1)]""", "DF0261")]
    [InlineData("""[Job("bad", Category = "lower case")]""", "DF0262")]
    public void Compiler_rejects_bad_job_declarations(string attributes, string code)
    {
        var bad = DynamicAssembly.Compile("t.jobsbad", $$"""
            namespace TJobsBad;
            using System.Threading.Tasks;
            using DotFoundry.Jobs;

            {{attributes}}
            public sealed class BadJob : IJob
            {
                public Task RunAsync(JobContext context) => Task.CompletedTask;
            }
            """, "TJobsBad" + Guid.NewGuid().ToString("N"));
        var error = Assert.ThrowsAny<Exception>(() => MetadataCompiler.Compile(typeof(JobQueueEntry).Assembly, bad));
        Assert.Contains(code, error.Message);
    }

    [Fact]
    public void Compiler_keeps_parameters_retries_and_category()
    {
        var model = MetadataCompiler.Compile(typeof(JobQueueEntry).Assembly, Package);
        var flaky = model.Jobs.Single(j => j.Id == "t.jobs:flaky");
        Assert.Equal((3, 30), (flaky.MaxAttempts, flaky.RerunDelaySeconds));
        var code = Assert.Single(model.Jobs.Single(j => j.Id == "t.jobs:needs-code").Parameters);
        Assert.Equal(("code", true), (code.Name, code.Required));
        Assert.Equal("POSTING", model.Jobs.Single(j => j.Id == "t.jobs:posting").Category);
    }

    // --- Integración ----------------------------------------------------------------------------------------------------

    private sealed record Setup(ServiceProvider Provider, EnvironmentRuntime Environment, FakeTimeProvider Clock) : IAsyncDisposable
    {
        public AsyncServiceScope Session(string? company = PostgresFixture.Company) => PlatformServices.Session(Provider, Environment, company);

        public JobQueueDispatcher Dispatcher => Provider.GetRequiredService<JobQueueDispatcher>();

        public Task<IReadOnlyList<Guid>> DispatchAsync() => Dispatcher.RunAsync(Environment, inline: true);

        public async Task<PlatformDbContext> ContextAsync()
        {
            var context = await Session(null).ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
            context.CurrentCompany = null;
            return context;
        }

        /// <summary>Lo que haría la página o el código: algo con la cola en una unidad de trabajo que se confirma.</summary>
        public async Task<T> QueueAsync<T>(Func<JobQueueService, Task<T>> action, string? company = PostgresFixture.Company)
        {
            await using var session = Session(company);
            var factory = session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
            await using var unit = await UnitOfWorkScope.BeginAsync(factory);
            var result = await action(new JobQueueService(unit.Context, session.ServiceProvider));
            await unit.CompleteAsync();
            return result;
        }

        public Task<Guid> CreateAsync<TJob>(JobQueueEntryOptions options) where TJob : IJob => QueueAsync(q => q.CreateAsync<TJob>(options));

        public async Task<JobQueueEntry?> EntryAsync(Guid id)
        {
            await using var context = await ContextAsync();
            return await context.Set<JobQueueEntry>().AsNoTracking().FirstOrDefaultAsync(e => e.Id == id);
        }

        public async Task<List<JobQueueLogEntry>> LogAsync(Guid id)
        {
            await using var context = await ContextAsync();
            return await context.Set<JobQueueLogEntry>().AsNoTracking().Where(l => l.EntryId == id).OrderBy(l => l.EntryNo).ToListAsync();
        }

        public ValueTask DisposeAsync() => Provider.DisposeAsync();
    }

    private Type JobType(string name) => Package.GetType("TJobs." + name)!;

    private async Task<Setup> StartAsync()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero));
        var provider = PlatformServices.Build(pg, clock, Package);
        var registry = await PlatformServices.StartAsync(provider);
        var setup = new Setup(provider, registry.Default, clock);
        await using var context = await setup.ContextAsync();
        // Cada prueba empieza con la cola vacía (también sin lo sembrado al arrancar, que correría al adelantar el reloj); el
        // registro se borra con SQL (la app no deja tocarlo).
        await context.Set<JobQueueEntry>().ExecuteDeleteAsync();
        await context.Database.ExecuteSqlRawAsync("delete from dotfoundry.job_queue_log_entry");
        Lines.Clear();
        FailTimes(0);
        return setup;
    }

    // Los tipos del paquete dinámico no se pueden nombrar en C#: se crean las entradas por el método genérico con reflexión.
    private static Task<Guid> CreateAsync(Setup setup, Type job, JobQueueEntryOptions options)
        => setup.QueueAsync(q => (Task<Guid>)typeof(JobQueueService).GetMethod(nameof(JobQueueService.CreateAsync))!.MakeGenericMethod(job).Invoke(q, [options, CancellationToken.None])!);

    [Fact]
    public async Task Installing_seeds_one_entry_per_company_and_one_for_the_environment()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        var factory = setup.Session().ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        await JobQueueSeeder.SyncAsync(factory, setup.Environment.Models.Current, [PostgresFixture.Company], setup.Clock.GetUtcNow());
        await using (var context = await setup.ContextAsync())
        {
            var seeded = await context.Set<JobQueueEntry>().AsNoTracking().Where(e => e.Seeded && e.Job.StartsWith("t.jobs:")).ToListAsync();
            var nightly = Assert.Single(seeded, e => e.Job == "t.jobs:nightly");
            Assert.Equal((PostgresFixture.Company, JobQueueStatus.Ready, "0 3 * * *", "UTC"), (nightly.Company, nightly.Status, nightly.Cron, nightly.TimeZone));
            Assert.Equal(new DateTimeOffset(2026, 12, 8, 3, 0, 0, TimeSpan.Zero), nightly.NextRunAt);
            Assert.Null(Assert.Single(seeded, e => e.Job == "t.jobs:global").Company);

            // Lo que el administrador cambia no lo pisa una nueva sincronización.
            await context.Set<JobQueueEntry>().Where(e => e.Id == nightly.Id).ExecuteUpdateAsync(u => u.SetProperty(e => e.Cron, "0 4 * * *"));
        }
        // Una empresa nueva recibe la suya.
        await using (var context = await setup.ContextAsync())
        {
            if (await context.Set<Company>().FindAsync("Second") is null)
            {
                context.Add(new Company { Name = "Second" });
                await context.SaveChangesAsync();
            }
        }
        await JobQueueSeeder.SyncAsync(factory, setup.Environment.Models.Current, [PostgresFixture.Company, "Second"], setup.Clock.GetUtcNow());
        await using (var context = await setup.ContextAsync())
        {
            var nightly = await context.Set<JobQueueEntry>().AsNoTracking().Where(e => e.Seeded && e.Job == "t.jobs:nightly").ToListAsync();
            Assert.Equal(["0 4 * * *", "0 3 * * *"], nightly.OrderBy(e => e.Company).Select(e => e.Cron));   // Main, Second
            Assert.Single(await context.Set<JobQueueEntry>().AsNoTracking().Where(e => e.Seeded && e.Job == "t.jobs:global").ToListAsync());
            await context.Set<JobQueueEntry>().Where(e => e.Company == "Second").ExecuteDeleteAsync();
            await context.Set<Company>().Where(c => c.Name == "Second").ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task A_failing_entry_is_retried_after_its_delay_and_then_finishes()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        FailTimes(2);
        var id = await CreateAsync(setup, JobType("FlakyJob"), new JobQueueEntryOptions { Description = "Flaky once" });

        Assert.Equal([id], await setup.DispatchAsync());
        var entry = (await setup.EntryAsync(id))!;
        Assert.Equal((JobQueueStatus.Ready, 1, "Not yet."), (entry.Status, entry.AttemptCount, entry.LastError));
        Assert.Equal(setup.Clock.GetUtcNow().AddSeconds(30), entry.NextRunAt);
        Assert.Empty(await setup.DispatchAsync());   // todavía no le toca

        setup.Clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Single(await setup.DispatchAsync());
        setup.Clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Single(await setup.DispatchAsync());

        // De un solo uso y con éxito: la entrada desaparece y queda el registro de los tres intentos.
        Assert.Null(await setup.EntryAsync(id));
        var log = await setup.LogAsync(id);
        Assert.Equal([(1, JobQueueLogStatus.Error), (2, JobQueueLogStatus.Error), (3, JobQueueLogStatus.Success)], log.Select(l => (l.Attempt, l.Status)));
        Assert.All(log, l => Assert.NotNull(l.EndedAt));
        Assert.Contains("Not yet.", log[0].ErrorCallStack);
        Assert.Equal(
            ["starting t.jobs:flaky 1", "flaky Main 1", "failed t.jobs:flaky 1 True",
             "starting t.jobs:flaky 2", "flaky Main 2", "failed t.jobs:flaky 2 True",
             "starting t.jobs:flaky 3", "flaky Main 3", "finished t.jobs:flaky 3"], Lines);
    }

    [Fact]
    public async Task An_entry_that_fails_every_attempt_stays_in_error_until_set_ready_again()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        FailTimes(10);
        var id = await CreateAsync(setup, JobType("FlakyJob"), new JobQueueEntryOptions { Recurring = true, MinutesBetweenRuns = 10, RerunDelaySeconds = 0 });
        Assert.Empty(await setup.DispatchAsync());   // recurrente cada 10 minutos: la primera, dentro de 10
        setup.Clock.Advance(TimeSpan.FromMinutes(10));
        for (var i = 0; i < 3; i++)
            Assert.Single(await setup.DispatchAsync());
        var entry = (await setup.EntryAsync(id))!;
        Assert.Equal((JobQueueStatus.Error, 3, (DateTimeOffset?)null), (entry.Status, entry.AttemptCount, entry.NextRunAt));
        Assert.Equal("failed t.jobs:flaky 3 False", Lines.Last());
        setup.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Empty(await setup.DispatchAsync());

        // «Set Status to Ready» pone los intentos a cero; con éxito, una recurrente vuelve a programarse.
        FailTimes(0);
        await setup.QueueAsync(async q => { await q.RunNowAsync(id); return 0; });
        Assert.Single(await setup.DispatchAsync());
        entry = (await setup.EntryAsync(id))!;
        Assert.Equal((JobQueueStatus.Ready, 0, (string?)null), (entry.Status, entry.AttemptCount, entry.LastError));
        Assert.Equal(setup.Clock.GetUtcNow().AddMinutes(10), entry.NextRunAt);
    }

    [Fact]
    public async Task Entries_of_one_category_never_run_at_the_same_time_and_two_dispatchers_take_each_entry_once()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        var first = await CreateAsync(setup, JobType("PostingJob"), new JobQueueEntryOptions { Description = "P1" });
        setup.Clock.Advance(TimeSpan.FromSeconds(1));
        var second = await CreateAsync(setup, JobType("PostingJob"), new JobQueueEntryOptions { Description = "P2" });
        await using (var context = await setup.ContextAsync())
            Assert.NotNull(await context.Set<JobQueueCategory>().FindAsync("POSTING"));   // la categoría se crea sola

        // Una pasada toma solo la primera de la categoría; la otra, en la siguiente.
        Assert.Equal([first], await setup.DispatchAsync());
        Assert.Equal([second], await setup.DispatchAsync());
        Assert.Equal(["posting P1", "posting P2"], Lines.Where(l => l.StartsWith("posting ")));

        // Diez entradas sin categoría y dos despachadores a la vez: cada una se ejecuta una sola vez.
        Lines.Clear();
        var ids = new List<Guid>();
        for (var i = 0; i < 10; i++)
            ids.Add(await CreateAsync(setup, JobType("NeedsCodeJob"), new JobQueueEntryOptions { Parameters = new Dictionary<string, string> { ["code"] = $"C{i}" } }));
        var runs = await Task.WhenAll(setup.DispatchAsync(), setup.Dispatcher.RunAsync(setup.Environment, inline: true));
        Assert.Equal(ids.Order(), runs.SelectMany(r => r).Order());
        var codes = Lines.Where(l => l.StartsWith("code ")).ToList();
        Assert.Equal(10, codes.Count);
        Assert.Equal(10, codes.Distinct().Count());
    }

    [Fact]
    public async Task Required_parameters_and_the_company_are_checked_before_an_entry_is_ready()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        var missing = await Assert.ThrowsAsync<PlatformException>(() => CreateAsync(setup, JobType("NeedsCodeJob"), new JobQueueEntryOptions()));
        Assert.Contains("code", missing.Message);
        Assert.Contains(JobQueueErrors.EntryNotRunnable, missing.Message);

        var badCron = await Assert.ThrowsAsync<PlatformException>(() => CreateAsync(setup, JobType("FlakyJob"), new JobQueueEntryOptions { Recurring = true, Cron = "every day" }));
        Assert.Contains(JobQueueErrors.EntryNotRunnable, badCron.Message);

        // En espera no se comprueba; al ponerla preparada, sí. Con el valor, corre con él.
        var held = await CreateAsync(setup, JobType("NeedsCodeJob"), new JobQueueEntryOptions { OnHold = true });
        Assert.Equal(JobQueueStatus.OnHold, (await setup.EntryAsync(held))!.Status);
        await Assert.ThrowsAsync<PlatformException>(() => setup.QueueAsync(async q => { await q.SetReadyAsync(held); return 0; }));
        await using (var context = await setup.ContextAsync())
            await context.Set<JobQueueParameter>().Where(p => p.EntryId == held && p.Name == "code").ExecuteUpdateAsync(u => u.SetProperty(p => p.Value, "X-9"));
        await setup.QueueAsync(async q => { await q.SetReadyAsync(held); return 0; });
        Assert.Single(await setup.DispatchAsync());
        Assert.Contains("code X-9", Lines);

        var unknown = await Assert.ThrowsAsync<PlatformException>(() => setup.QueueAsync(async q => { await q.SetOnHoldAsync(Guid.NewGuid()); return 0; }));
        Assert.Contains(JobQueueErrors.EntryNotFound, unknown.Message);
    }

    [Fact]
    public async Task A_job_creates_entries_through_IJobQueue()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        await CreateAsync(setup, JobType("SpawnerJob"), new JobQueueEntryOptions());
        Assert.Single(await setup.DispatchAsync());
        await using (var context = await setup.ContextAsync())
        {
            var spawned = await context.Set<JobQueueEntry>().AsNoTracking().SingleAsync(e => e.Description == "Spawned");
            Assert.Equal((JobQueueStatus.Ready, PostgresFixture.Company), (spawned.Status, spawned.Company));
        }
        Assert.Single(await setup.DispatchAsync());
        Assert.Contains("code S-1", Lines);
    }

    [Fact]
    public async Task The_watchdog_fails_an_entry_left_in_process_and_closes_its_log_line()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        var id = await CreateAsync(setup, JobType("PostingJob"), new JobQueueEntryOptions { TimeoutMinutes = 1, OnHold = true });
        var now = setup.Clock.GetUtcNow();
        await using (var context = await setup.ContextAsync())
        {
            // Como si un proceso la hubiese tomado y se hubiese caído a mitad.
            await context.Set<JobQueueEntry>().Where(e => e.Id == id)
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.Status, JobQueueStatus.InProcess).SetProperty(e => e.StartedAt, now).SetProperty(e => e.AttemptCount, 1));
            context.Add(new JobQueueLogEntry { EntryId = id, Job = "t.jobs:posting", Status = JobQueueLogStatus.InProcess, StartedAt = now, Attempt = 1, UserName = "SYSTEM" });
            await context.SaveChangesAsync();
        }
        setup.Clock.Advance(TimeSpan.FromMinutes(3));   // dentro del margen (1 + 5 minutos)
        await setup.DispatchAsync();
        Assert.Equal(JobQueueStatus.InProcess, (await setup.EntryAsync(id))!.Status);
        // Mientras está en marcha, ni en espera ni ejecutar ahora.
        await Assert.ThrowsAsync<PlatformException>(() => setup.QueueAsync(async q => { await q.SetOnHoldAsync(id); return 0; }));

        setup.Clock.Advance(TimeSpan.FromMinutes(4));
        Assert.Empty(await setup.DispatchAsync());
        var entry = (await setup.EntryAsync(id))!;
        Assert.Equal(JobQueueStatus.Error, entry.Status);
        Assert.Contains("stopped", entry.LastError);
        var line = Assert.Single(await setup.LogAsync(id));
        Assert.Equal(JobQueueLogStatus.Error, line.Status);
        Assert.NotNull(line.EndedAt);
    }

    [Fact]
    public async Task Entries_of_an_uninstalled_extension_go_on_hold()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        Guid id;
        await using (var context = await setup.ContextAsync())
        {
            var gone = new JobQueueEntry { Id = Guid.CreateVersion7(), Job = "t.gone:cleanup", Status = JobQueueStatus.Ready, NextRunAt = setup.Clock.GetUtcNow(), Company = PostgresFixture.Company };
            context.Add(gone);
            await context.SaveChangesAsync();
            id = gone.Id;
        }
        var factory = setup.Session().ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        await JobQueueSeeder.SyncAsync(factory, setup.Environment.Models.Current, [PostgresFixture.Company], setup.Clock.GetUtcNow());
        var entry = (await setup.EntryAsync(id))!;
        Assert.Equal((JobQueueStatus.OnHold, (DateTimeOffset?)null), (entry.Status, entry.NextRunAt));
        Assert.Contains("t.gone:cleanup", entry.LastError);
        Assert.Empty(await setup.DispatchAsync());
    }

    [Fact]
    public async Task Log_entries_cannot_be_changed_by_the_app_and_old_ones_are_cleaned()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        var id = await CreateAsync(setup, JobType("PostingJob"), new JobQueueEntryOptions { Description = "Logged" });
        await setup.DispatchAsync();
        await using (var context = await setup.ContextAsync())
        {
            var line = await context.Set<JobQueueLogEntry>().SingleAsync(l => l.EntryId == id);
            line.ErrorMessage = "tampered";
            await Assert.ThrowsAnyAsync<Exception>(() => context.SaveChangesAsync());
        }
        var factory = setup.Session().ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        Assert.Equal(0, await JobQueueLogRetention.CleanAsync(factory, 30, setup.Clock.GetUtcNow()));
        Assert.Equal(1, await JobQueueLogRetention.CleanAsync(factory, 30, setup.Clock.GetUtcNow().AddDays(31)));
        Assert.Empty(await setup.LogAsync(id));
    }
}
