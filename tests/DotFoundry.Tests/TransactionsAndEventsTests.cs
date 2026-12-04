using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using DotFoundry.Data;
using DotFoundry.Events;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Bloqueos, confirmación a mitad y eventos (03/12/2026, puntos 2.6 y 3.1 del repaso): <c>ForUpdate</c> y <c>LockTable</c>,
/// la espera máxima de un bloqueo, <c>CommitAsync</c> y dónde se niega, <c>OnBeforeValidate</c> y <c>ValidateAsync</c> desde
/// código, los eventos de acción y <see cref="HandledEvent"/>.
/// </summary>
public class TransactionsAndEventsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly Assembly Package = DynamicAssembly.Compile("t.txev", """
        namespace TxEv;
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading;
        using System.Threading.Tasks;
        using DotFoundry.Events;

        public static class Trace { public static readonly List<string> Steps = new(); }

        [Table("counter"), Caption("Counter")]
        public class Counter : TableEntity
        {
            [Key, MaxLength(10), Field("code")] public string Code { get; set; } = "";
            [Field("value")] public int Value { get; set; }
            [Field("limit")] public decimal Limit { get; set; }

            public override async Task OnInsertAsync(IDataContext data, CancellationToken cancellationToken)
            {
                if (Code == "COMMIT") await data.CommitAsync(cancellationToken);
            }

            public override async Task OnValidateAsync(string fieldName, IDataContext data, CancellationToken cancellationToken)
            {
                if (fieldName == nameof(Limit)) Trace.Steps.Add("OnValidate");
                if (fieldName == nameof(Value) && Value == -1) await data.CommitAsync(cancellationToken);
            }
        }

        [Page, Caption("Counter")]
        public class CounterCard : CardPage<Counter>
        {
            protected override void Build(CardBuilder<Counter> card) => card.Group("General", g => g.Field(c => c.Code));

            [PageAction("Bump")]
            public void Bump(Counter counter) { counter.Value++; Trace.Steps.Add("Bump"); }

            [PageAction("Commit then fail")]
            public async Task CommitThenFail(Counter counter, IDataContext data, CancellationToken cancellationToken)
            {
                counter.Value = 100;
                await data.CommitAsync(cancellationToken);
                counter.Value = 200;
                throw new PlatformException("Failed after the commit.");
            }

            [PageAction("Commit")]
            public Task Commit(IDataContext data, CancellationToken cancellationToken) => data.CommitAsync(cancellationToken);

            [PageAction("Set limit")]
            public Task SetLimit(Counter counter, IDataContext data) => data.ValidateAsync(counter, c => c.Limit, 500m);
        }

        public class CounterSubscribers
        {
            [EventSubscriber(typeof(CounterCard), nameof(CounterCard.Bump), ActionEvent.OnBefore)]
            public void BeforeBump(Counter counter, PageActionEvent e, ActionContext<Counter> context)
            {
                Trace.Steps.Add("Before");
                if (counter.Code == "NO") throw new PlatformException("Refused by a subscriber.");
                if (counter.Code == "SKIP") { counter.Value = 50; e.Handled = true; }
            }

            [EventSubscriber(typeof(CounterCard), nameof(CounterCard.Bump), ActionEvent.OnAfter)]
            public void AfterBump(PageActionEvent e, IQueryable<Counter> selected) => Trace.Steps.Add("After:" + e.Handled + ":" + selected.Count());

            [EventSubscriber(typeof(Counter), TableEvent.OnBeforeValidate, Field = nameof(Counter.Limit))]
            public void BeforeLimit(Counter counter, string fieldName)
            {
                Trace.Steps.Add("Before:" + counter.Limit);
                if (counter.Limit > 1000) throw new FieldValidationException(nameof(Counter.Limit), "Too high.");
            }

            [EventSubscriber(typeof(Counter), TableEvent.OnAfterValidate, Field = nameof(Counter.Limit))]
            public void AfterLimit(Counter counter) => Trace.Steps.Add("After:" + counter.Limit);

            [EventSubscriber(typeof(Counter), TableEvent.OnAfterModify)]
            public async Task Modified(Counter counter, IDataContext data)
            {
                if (counter.Code == "SUBCOMMIT") await data.CommitAsync();
            }
        }

        public sealed class Discount : HandledEvent { public decimal Value { get; set; } }

        public class VipDiscount { [EventSubscriber] public void Apply(Discount e) { e.Value = 15; e.Handled = true; } }
        public class LateDiscount { [EventSubscriber] public void Apply(Discount e) { e.Value = 99; } }
        """, "TxEv");

    private static readonly MetadataModel Model = MetadataCompiler.Compile(Package);
    private static readonly Type Counter = Package.GetType("TxEv.Counter")!;
    private static List<string> Trace => (List<string>)Package.GetType("TxEv.Trace")!.GetField("Steps")!.GetValue(null)!;

    public async ValueTask InitializeAsync()
    {
        if (!pg.IsAvailable) return;
        await using var context = pg.CreateContext(Model);
        await pg.Synchronizer(context).SynchronizeAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static TableEntity NewCounter(string code, int value = 0)
    {
        var row = (TableEntity)Activator.CreateInstance(Counter)!;
        Counter.GetProperty("Code")!.SetValue(row, code);
        Counter.GetProperty("Value")!.SetValue(row, value);
        return row;
    }

    private static int ValueOf(object row) => (int)Counter.GetProperty("Value")!.GetValue(row)!;

    private async Task SeedAsync(params string[] codes)
    {
        await using var db = pg.CreateContext(Model);
        foreach (var code in codes)
            db.Data.Add(NewCounter(code));
        await db.SaveChangesAsync();
    }

    /// <summary>Las filas de la tabla con esos códigos, en una consulta con o sin bloqueo (por reflexión: el tipo es dinámico).</summary>
    private static Task<List<TableEntity>> ReadAsync(PlatformDbContext db, string code, LockWait? wait)
        => (Task<List<TableEntity>>)typeof(TransactionsAndEventsTests).GetMethod(nameof(ReadTypedAsync), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(Counter).Invoke(null, [db, code, wait])!;

    private static async Task<List<TableEntity>> ReadTypedAsync<T>(PlatformDbContext db, string code, LockWait? wait) where T : TableEntity
    {
        var query = db.Data.Query<T>().Where(c => EF.Property<string>(c, "Code") == code);
        if (wait is { } w) query = query.ForUpdate(w);
        return [.. (await query.ToListAsync()).Cast<TableEntity>()];
    }

    [Fact]
    public async Task ForUpdate_makes_a_second_session_wait_until_the_first_commits()
    {
        pg.SkipIfUnavailable();
        await SeedAsync("LOCK1");
        await using var first = pg.CreateContext(Model);
        await using var second = pg.CreateContext(Model);
        await using var tx1 = await first.Database.BeginTransactionAsync();
        var mine = (await ReadAsync(first, "LOCK1", LockWait.Wait)).Single();
        await using var tx2 = await second.Database.BeginTransactionAsync();
        var waiting = ReadAsync(second, "LOCK1", LockWait.Wait);
        await Task.Delay(400);
        Assert.False(waiting.IsCompleted);

        Counter.GetProperty("Value")!.SetValue(mine, ValueOf(mine) + 1);
        await first.SaveChangesAsync();
        await tx1.CommitAsync();
        var theirs = (await waiting).Single();
        Assert.Equal(1, ValueOf(theirs));
    }

    [Fact]
    public async Task NoWait_fails_at_once_SkipLocked_skips_and_the_lock_timeout_applies()
    {
        pg.SkipIfUnavailable();
        await SeedAsync("Q1", "Q2");
        await using var first = pg.CreateContext(Model);
        await using var second = pg.CreateContext(Model);
        await using var tx1 = await first.Database.BeginTransactionAsync();
        await ReadAsync(first, "Q1", LockWait.Wait);

        await using var tx2 = await second.Database.BeginTransactionAsync();
        // Cada transacción abre con la espera máxima de la plataforma.
        Assert.Equal("10s", await second.Database.SqlQueryRaw<string>("SHOW lock_timeout").ToListAsync().ContinueWith(t => t.Result.Single()));
        var error = await Assert.ThrowsAnyAsync<Exception>(() => ReadAsync(second, "Q1", LockWait.NoWait));
        Assert.Equal(PostgresErrorCodes.LockNotAvailable, Assert.IsType<PostgresException>(error.InnerException ?? error).SqlState);
        await tx2.RollbackAsync();

        await using var tx3 = await second.Database.BeginTransactionAsync();
        Assert.Empty(await ReadAsync(second, "Q1", LockWait.SkipLocked));
        Assert.Single(await ReadAsync(second, "Q2", LockWait.SkipLocked));
        await tx3.RollbackAsync();

        // Con una espera corta, la segunda sesión se rinde y el usuario ve el mensaje de bloqueo.
        await using var tx4 = await second.Database.BeginTransactionAsync();
        await second.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '300ms'");
        var timeout = await Assert.ThrowsAnyAsync<Exception>(() => ReadAsync(second, "Q1", LockWait.Wait));
        var translated = UserErrors.Translate(timeout, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, "test");
        Assert.Contains("being updated in a transaction done by another session", translated!.Message);
    }

    [Fact]
    public async Task ForUpdate_on_an_aggregate_is_a_clear_error_and_the_locking_clause_names_the_root_table()
    {
        pg.SkipIfUnavailable();
        await using var db = pg.CreateContext(Model);
        var count = (Task<int>)typeof(TransactionsAndEventsTests).GetMethod(nameof(CountLockedAsync), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(Counter).Invoke(null, [db])!;
        var error = await Assert.ThrowsAsync<PlatformException>(() => count);
        Assert.Contains(LockingInterceptor.ForUpdateOnAggregate, error.Message);

        Assert.Equal("c", LockingInterceptor.RootAlias("-- dotfoundry:for-update:Wait\n\nSELECT c.code, (SELECT count(*) FROM x AS y) FROM \"t_txev\".\"counter\" AS c LEFT JOIN e AS e0 ON TRUE WHERE c.code = @p LIMIT 1"));
        Assert.Equal("c0", LockingInterceptor.RootAlias("SELECT c0.code FROM (SELECT c.code FROM s.counter AS c LIMIT 2) AS c0 LEFT JOIN s.x AS x ON TRUE"));
        await using var command = new NpgsqlCommand("-- dotfoundry:for-update:SkipLocked\n\nSELECT c.code FROM s.counter AS c LIMIT 1;");
        LockingInterceptor.AddLocking(command);
        Assert.EndsWith("LIMIT 1 FOR UPDATE OF c SKIP LOCKED", command.CommandText);
    }

    private static async Task<int> CountLockedAsync<T>(PlatformDbContext db) where T : TableEntity => await db.Data.Query<T>().ForUpdate().CountAsync();

    [Fact]
    public async Task LockTable_locks_every_read_of_the_table_until_CommitAsync()
    {
        pg.SkipIfUnavailable();
        await SeedAsync("LT1");
        var factory = new FixtureFactory(pg);
        await using var unit = await UnitOfWorkScope.BeginAsync(factory);
        var tracked = (await ReadAsync(unit.Context, "LT1", null)).Single();
        var lockTable = typeof(IDataContext).GetMethod(nameof(IDataContext.LockTable))!.MakeGenericMethod(Counter);
        lockTable.Invoke(unit.Context.Data, null);
        // FindAsync relee bloqueada la copia que ya rastreaba.
        var find = typeof(IDataContext).GetMethod(nameof(IDataContext.FindAsync))!.MakeGenericMethod(Counter);
        var found = await (dynamic)find.Invoke(unit.Context.Data, [new object?[] { "LT1" }])!;
        Assert.Same(tracked, (object)found);

        await using var other = pg.CreateContext(Model);
        await using (await other.Database.BeginTransactionAsync())
            await Assert.ThrowsAnyAsync<Exception>(() => ReadAsync(other, "LT1", LockWait.NoWait));
        await unit.Context.Data.CommitAsync();
        Assert.True(unit.Context.Committed);
        await using (await other.Database.BeginTransactionAsync())
            Assert.Single(await ReadAsync(other, "LT1", LockWait.NoWait));
        // Tras el commit la tabla ya no se bloquea sola.
        await ReadAsync(unit.Context, "LT1", null);
        await using (await other.Database.BeginTransactionAsync())
            Assert.Single(await ReadAsync(other, "LT1", LockWait.NoWait));
    }

    private sealed class FixtureFactory(PostgresFixture pg) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(Model);
    }

    [Fact]
    public async Task Actions_commit_midway_and_commit_is_refused_inside_saves_validations_and_shared_transactions()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow), Package);
        var registry = await PlatformServices.StartAsync(provider);
        var environment = registry.Default;
        var model = environment.Models.Current;
        var table = model.FindTable(Counter)!;
        var page = model.FindPage("TxEv.CounterCard")!;
        await using var session = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var runner = session.ServiceProvider.GetRequiredService<PageActionRunner>();
        PageActionMetadata Action(string name) => page.Actions.Single(a => a.Name == name);

        var row = NewCounter("C1");
        await tables.SaveAsync(table, row, null);
        // Lo confirmado antes del error queda; lo de después, no. La interfaz sabe que tiene que recargar.
        var failed = await Assert.ThrowsAsync<PartlyCommittedException>(() => runner.RunAsync(page, Action("CommitThenFail"), ActionTarget.Record(table, row.SystemId)));
        Assert.Contains("Failed after the commit.", failed.Message);
        Assert.Equal(100, ValueOf((await tables.FindAsync(table, row.SystemId))!.Entity));

        // En un gancho de inserción, en un suscriptor de un evento de tabla y en una validación, no.
        var hook = await Assert.ThrowsAsync<PlatformException>(() => tables.SaveAsync(table, NewCounter("COMMIT"), null));
        Assert.Contains("while records are being saved", hook.Message);
        var sub = NewCounter("SUBCOMMIT");
        await tables.SaveAsync(table, sub, null);
        var stored = await tables.FindAsync(table, sub.SystemId);
        Counter.GetProperty("Value")!.SetValue(stored!.Entity, 5);
        var subscriber = await Assert.ThrowsAsync<PlatformException>(() => tables.SaveAsync(table, stored.Entity, stored.Version));
        Assert.Contains("while records are being saved", subscriber.Message);
        var events = session.ServiceProvider.GetRequiredService<EventDispatcher>();
        var validation = await Assert.ThrowsAsync<PlatformException>(() => events.ValidateAsync(row, table.Field("Value"), -1));
        Assert.Contains("while a field is being validated", validation.Message);
        // Dentro de la transacción compartida de una inserción profunda, tampoco.
        var shared = await Assert.ThrowsAsync<PlatformException>(() => tables.InTransactionAsync(() => runner.RunAsync(page, Action("Commit"), ActionTarget.Record(table, row.SystemId))));
        Assert.Contains("several records together", shared.Message);
    }

    [Fact]
    public async Task Validation_runs_before_table_and_after_subscribers_in_order_from_the_card_and_from_code()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow), Package);
        var registry = await PlatformServices.StartAsync(provider);
        var environment = registry.Default;
        var model = environment.Models.Current;
        var table = model.FindTable(Counter)!;
        var page = model.FindPage("TxEv.CounterCard")!;
        await using var session = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var events = session.ServiceProvider.GetRequiredService<EventDispatcher>();
        var limit = table.Field("Limit");

        var row = NewCounter("V1");
        await tables.SaveAsync(table, row, null);
        Trace.Clear();
        await events.ValidateAsync(row, limit, 300m);
        Assert.Equal(["Before:300", "OnValidate", "After:300"], Trace);

        // Un suscriptor de antes que rechaza: el campo vuelve a su valor y el error sale junto a él.
        Trace.Clear();
        var error = await Assert.ThrowsAsync<FieldValidationException>(() => events.ValidateAsync(row, limit, 2000m));
        Assert.Equal("Limit", error.FieldName);
        Assert.Equal(300m, limit.GetValue(row));
        Assert.Equal(["Before:2000"], Trace);

        // Desde el código, el mismo camino: data.ValidateAsync dentro de la acción.
        Trace.Clear();
        await session.ServiceProvider.GetRequiredService<PageActionRunner>().RunAsync(page, page.Actions.Single(a => a.Name == "SetLimit"), ActionTarget.Record(table, row.SystemId));
        Assert.Equal(["Before:500", "OnValidate", "After:500"], Trace);
        Assert.Equal(500m, limit.GetValue((await tables.FindAsync(table, row.SystemId))!.Entity));
    }

    [Fact]
    public async Task Action_subscribers_run_around_the_action_can_refuse_it_or_replace_it_and_handled_events_stop_at_the_first()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow), Package);
        var registry = await PlatformServices.StartAsync(provider);
        var environment = registry.Default;
        var model = environment.Models.Current;
        var table = model.FindTable(Counter)!;
        var page = model.FindPage("TxEv.CounterCard")!;
        var bump = page.Actions.Single(a => a.Name == "Bump");
        await using var session = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var runner = session.ServiceProvider.GetRequiredService<PageActionRunner>();
        async Task<int> Stored(Guid id) => ValueOf((await tables.FindAsync(table, id))!.Entity);

        var plain = NewCounter("A1");
        var refused = NewCounter("NO");
        var replaced = NewCounter("SKIP");
        foreach (var row in new[] { plain, refused, replaced }) await tables.SaveAsync(table, row, null);

        Trace.Clear();
        await runner.RunAsync(page, bump, ActionTarget.Record(table, plain.SystemId));
        Assert.Equal(["Before", "Bump", "After:False:1"], Trace);
        Assert.Equal(1, await Stored(plain.SystemId));

        Trace.Clear();
        var error = await Assert.ThrowsAsync<PlatformException>(() => runner.RunAsync(page, bump, ActionTarget.Record(table, refused.SystemId)));
        Assert.Equal("Refused by a subscriber.", error.Message);
        Assert.Equal(["Before"], Trace);
        Assert.Equal(0, await Stored(refused.SystemId));

        Trace.Clear();
        await runner.RunAsync(page, bump, ActionTarget.Record(table, replaced.SystemId));
        Assert.Equal(["Before", "After:True:1"], Trace);
        Assert.Equal(50, await Stored(replaced.SystemId));

        // Un HandledEvent: el primer suscriptor que lo resuelve corta la cadena y el publicador ve su valor.
        var discountType = Package.GetType("TxEv.Discount")!;
        var discount = (HandledEvent)Activator.CreateInstance(discountType)!;
        await using var db = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
        await using (ExtensionExecution.Begin(db, session.ServiceProvider, environment.Services))
        {
            var publish = typeof(IEventPublisher).GetMethod(nameof(IEventPublisher.PublishAsync))!.MakeGenericMethod(discountType);
            await (Task)publish.Invoke(session.ServiceProvider.GetRequiredService<IEventPublisher>(), [discount, CancellationToken.None])!;
        }
        Assert.True(discount.Handled);
        Assert.Equal(15m, discountType.GetProperty("Value")!.GetValue(discount));
    }

    [Fact]
    public async Task Fabrikam_warns_before_Acme_blocks_a_customer_with_vehicles()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow), typeof(Acme.Customers.Customer).Assembly, typeof(Fabrikam.Vehicles.Vehicle).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        var environment = registry.Default;
        var model = environment.Models.Current;
        var customers = model.FindTable(typeof(Acme.Customers.Customer))!;
        var card = model.FindPage(typeof(Acme.Customers.CustomerCard).FullName!)!;
        await using var session = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var customer = new Acme.Customers.Customer { No = "TXF1", Name = "Fleet owner", Kind = Acme.Customers.CustomerKind.Company };
        await tables.SaveAsync(customers, customer, null);
        await tables.SaveAsync(model.FindTable(typeof(Fabrikam.Vehicles.Vehicle))!, new Fabrikam.Vehicles.Vehicle { Plate = "TXF-1", Model = "Van", CustomerNo = "TXF1", InServiceSince = new DateOnly(2026, 1, 1) }, null);

        var outcome = await session.ServiceProvider.GetRequiredService<PageActionRunner>()
            .RunAsync(card, card.Actions.Single(a => a.Name == nameof(Acme.Customers.CustomerCard.ToggleBlocked)), ActionTarget.Record(customers, customer.SystemId));
        Assert.Equal(["1 vehicle(s) of Fleet owner will be released.", "Fleet owner is now blocked."], outcome.Messages);
    }

    [Fact]
    public void An_action_subscriber_must_name_an_installed_page_an_existing_action_and_parameters_it_can_receive_DF0190()
    {
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.txbad", """
            namespace TxBad;
            using DotFoundry.Events;
            [Table("thing")] public class Thing : TableEntity { [Key, Field("code")] public string Code { get; set; } = ""; }
            [Table("other")] public class Other : TableEntity { [Key, Field("code")] public string Code { get; set; } = ""; }
            [Page] public class ThingCard : CardPage<Thing>
            {
                protected override void Build(CardBuilder<Thing> card) => card.Group("General", g => g.Field(c => c.Code));
                [PageAction("Go")] public void Go() { }
            }
            public class Bad
            {
                [EventSubscriber(typeof(ThingCard), "Missing", ActionEvent.OnBefore)] public void A() { }
                [EventSubscriber(typeof(ThingCard), nameof(ThingCard.Go), ActionEvent.OnAfter)] public void B(Other other) { }
                [EventSubscriber(typeof(ThingCard), nameof(ThingCard.Go), ActionEvent.OnAfter)] public void C(int count) { }
                [EventSubscriber(typeof(ThingCard), nameof(ThingCard.Go), ActionEvent.OnBefore)] public void Fine(Thing thing, PageActionEvent e) { }
            }
            """, "TxBad")));
        var ours = errors.Errors.Where(e => e.Code == MetadataErrorCodes.InvalidActionSubscriber).ToList();
        Assert.Equal(3, ours.Count);
        Assert.Contains(ours, e => e.Message.Contains("has no such action"));
        Assert.Contains(ours, e => e.Message.Contains("receives a Other"));
        Assert.Contains(ours, e => e.Message.Contains("Int32"));
    }
}
