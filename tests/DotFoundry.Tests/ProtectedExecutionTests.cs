using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Actions;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Protected execution and collected errors: <c>TryRunAsync</c> undoing the database and the tracked rows, isolated
/// subscribers, <c>NoCommit</c>, actions that collect errors (also the field rules of their save), fixes and the API's
/// <c>details</c>.
/// </summary>
public class ProtectedExecutionTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly Assembly Package = DynamicAssembly.Compile("t.protect", """
        namespace Protect;
        using System.Threading;
        using System.Threading.Tasks;
        using DotFoundry.Events;

        [Table("item")]
        public class Item : TableEntity
        {
            [Key, MaxLength(10)] public string Code { get; set; } = "";
            [MaxLength(5)] public string Name { get; set; } = "";
            public int Qty { get; set; }
        }

        [Table("note")]
        public class Note : TableEntity
        {
            [Key, AutoIncrement] public int No { get; set; }
            [MaxLength(50)] public string Text { get; set; } = "";
        }

        [Page]
        public class ItemCard : CardPage<Item>
        {
            protected override void Build(CardBuilder<Item> card) => card.Group("General", g => { g.Field(i => i.Code); g.Field(i => i.Name); g.Field(i => i.Qty); });

            [PageAction("Check", CollectErrors = CollectMode.On)]
            public void Check(Item item, IDataContext data)
            {
                item.TestField(item.Name);
                item.TestField(item.Qty);
                ErrorCollector.Report(UserError.For(item, i => i.Qty, "Qty must be one.").WithData("qty", "1").WithAction(ErrorAction.Fix<SetQty>("Set to 1")));
                data.Add(new Note { Text = "checked" });
            }

            [PageAction("Long names", CollectErrors = CollectMode.On)]
            public void LongNames(IDataContext data)
            {
                data.Add(new Item { Code = "L1", Name = "TOOLONG1" });
                data.Add(new Item { Code = "L2", Name = "TOOLONG2" });
            }

            [PageAction("Strict", NoCommit = true)]
            public async Task Strict(IDataContext data)
            {
                data.Add(new Note { Text = "strict" });
                await data.CommitAsync();
            }

            [PageAction("Bump")]
            public void Bump(Item item) => item.Qty++;
        }

        public class SetQty : IErrorFix
        {
            public async Task FixAsync(ErrorFixContext context)
            {
                var item = await context.RecordAsync<Item>();
                item!.Qty = int.Parse(context.Error.Data["qty"]);
            }
        }

        public class Subscribers
        {
            [EventSubscriber<Item>(TableEvent.OnAfterInsert, Isolated = true)]
            public void AfterInsert(Item item, IDataContext data)
            {
                data.Add(new Note { Text = "isolated:" + item.Code });
                if (item.Code.Contains("BAD")) throw new System.InvalidOperationException("Boom");
            }

            [EventSubscriber<ItemCard>(nameof(ItemCard.Bump), ActionEvent.OnAfter, Isolated = true)]
            public void AfterBump(Item item, IDataContext data)
            {
                data.Add(new Note { Text = "bumped:" + item.Qty });
                if (item.Qty > 1) throw new PlatformException("Not twice.");
            }
        }
        """, "Protect");

    private static readonly MetadataModel Model = MetadataCompiler.Compile(Package);
    private static readonly Type Item = Package.GetType("Protect.Item")!;
    private static readonly Type Note = Package.GetType("Protect.Note")!;

    public async ValueTask InitializeAsync()
    {
        if (!pg.IsAvailable) return;
        await using var context = pg.CreateContext(Model);
        await pg.Synchronizer(context).SynchronizeAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static TableEntity NewItem(string code, int qty = 0, string name = "")
    {
        var row = (TableEntity)Activator.CreateInstance(Item)!;
        Set(row, "Code", code);
        Set(row, "Qty", qty);
        Set(row, "Name", name);
        return row;
    }

    private static TableEntity NewNote(string text)
    {
        var row = (TableEntity)Activator.CreateInstance(Note)!;
        Set(row, "Text", text);
        return row;
    }

    private static void Set(object row, string property, object? value) => row.GetType().GetProperty(property)!.SetValue(row, value);
    private static object? Get(object row, string property) => row.GetType().GetProperty(property)!.GetValue(row);

    /// <summary>The stored rows, read from the fixture's database or, with <paramref name="tables"/>, from the environment's.</summary>
    private async Task<List<TableEntity>> RowsAsync(Type type, TableService? tables, MetadataModel? model)
    {
        if (tables is not null)
            return [.. (await tables.ListAsync(model!.FindTable(type)!, new DotFoundry.Data.Querying.ListQuery { Take = 1000 }, count: false)).Items];
        await using var db = pg.CreateContext(Model);
        return await db.Query(db.Metadata.FindTable(type)!).AsNoTracking().ToListAsync();
    }

    private async Task<TableEntity?> ItemAsync(string code, TableService? tables = null, MetadataModel? model = null)
        => (await RowsAsync(Item, tables, model)).SingleOrDefault(i => (string)Get(i, "Code")! == code);

    private async Task<List<string>> NotesAsync(TableService tables, MetadataModel model) => [.. (await RowsAsync(Note, tables, model)).Select(n => (string)Get(n, "Text")!)];

    [Fact]
    public async Task TryRunAsync_undoes_the_database_and_the_tracked_rows_when_the_work_fails()
    {
        pg.SkipIfUnavailable();
        await using var db = pg.CreateContext(Model);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var kept = NewItem("TR-KEEP", 1);
        var deleted = NewItem("TR-DEL", 2);
        db.Data.Add(kept);
        db.Data.Add(deleted);

        var added = NewItem("TR-ADD");
        var result = await db.Data.TryRunAsync(async () =>
        {
            Set(kept, "Qty", 50);
            db.Data.Remove(deleted);
            db.Data.Add(added);
            await db.Data.SaveChangesAsync();
            throw new PlatformException("Not this time.");
        });

        Assert.False(result.Succeeded);
        Assert.Equal("Not this time.", result.Message);
        // The pending rows were written before the work, so they stay; the work's changes are gone in memory and in the database.
        Assert.Equal(1, Get(kept, "Qty"));
        Assert.Equal(EntityState.Unchanged, db.Entry(kept).State);
        Assert.Equal(EntityState.Unchanged, db.Entry(deleted).State);
        Assert.Equal(EntityState.Detached, db.Entry(added).State);
        var codes = await db.Query(Model.FindTable(Item)!).AsNoTracking().Select(i => i.SystemId).ToListAsync();
        Assert.Contains(kept.SystemId, codes);
        Assert.Contains(deleted.SystemId, codes);
        Assert.DoesNotContain(added.SystemId, codes);

        // The context keeps working: a later change and a successful protected block are saved.
        Set(kept, "Qty", 7);
        Assert.True((await db.Data.TryRunAsync(() => { Set(deleted, "Qty", 9); return Task.CompletedTask; })).Succeeded);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        Assert.Equal(7, Get((await ItemAsync("TR-KEEP"))!, "Qty"));
        Assert.Equal(9, Get((await ItemAsync("TR-DEL"))!, "Qty"));
        Assert.Null(await ItemAsync("TR-ADD"));
    }

    [Fact]
    public async Task TryRunAsync_nests_refuses_commits_and_lets_cancellation_through()
    {
        pg.SkipIfUnavailable();
        // Without a transaction of its own the context gets one for the protected work.
        await using var db = pg.CreateContext(Model);
        var outer = await db.Data.TryRunAsync(async () =>
        {
            db.Data.Add(NewItem("TN-OUT"));
            var inner = await db.Data.TryRunAsync(() =>
            {
                db.Data.Add(NewItem("TN-IN"));
                throw new PlatformException("Inner failure.");
            });
            Assert.Equal("Inner failure.", inner.Message);
        });
        Assert.True(outer.Succeeded);
        Assert.NotNull(await ItemAsync("TN-OUT"));
        Assert.Null(await ItemAsync("TN-IN"));

        var commit = await db.Data.TryRunAsync(() => db.Data.CommitAsync());
        Assert.Contains(ProtectedExecutionErrors.CommitInProtectedWork, commit.Message);

        await Assert.ThrowsAsync<OperationCanceledException>(() => db.Data.TryRunAsync(() =>
        {
            db.Data.Add(NewItem("TN-CANCEL"));
            throw new OperationCanceledException();
        }));
        Assert.Null(await ItemAsync("TN-CANCEL"));
        Assert.DoesNotContain(db.ChangeTracker.Entries(), e => e.State != EntityState.Unchanged);
    }

    [Fact]
    public void Isolated_is_refused_where_throwing_is_how_a_subscriber_rejects()
    {
        var package = DynamicAssembly.Compile("t.protect.bad", """
            namespace ProtectBad;
            using DotFoundry.Events;
            [Table("thing")] public class Thing : TableEntity { [Key, MaxLength(10)] public string Code { get; set; } = ""; }
            public class Subscribers
            {
                [EventSubscriber<Thing>(TableEvent.OnBeforeInsert, Isolated = true)] public void Before(Thing thing) { }
                [EventSubscriber<Thing>(TableEvent.OnAfterValidate, Isolated = true)] public void Validated(Thing thing) { }
                [EventSubscriber<Thing>(TableEvent.OnAfterInsert, Isolated = true)] public void After(Thing thing) { }
            }
            """, "ProtectBad");
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(package));
        Assert.Equal(2, error.Errors.Count);
        Assert.All(error.Errors, e => Assert.Equal(MetadataErrorCodes.InvalidIsolatedSubscriber, e.Code));
        Assert.Contains(error.Errors, e => e.Message.Contains("OnBeforeInsert"));
        Assert.Contains(error.Errors, e => e.Message.Contains("OnAfterValidate"));
    }

    [Fact]
    public async Task Isolated_subscribers_are_undone_without_failing_the_save_or_the_action()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow), Package);
        var environment = (await PlatformServices.StartAsync(provider)).Default;
        var model = environment.Models.Current;
        var table = model.FindTable(Item)!;
        var page = model.FindPage("Protect.ItemCard")!;
        await using var session = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var runner = session.ServiceProvider.GetRequiredService<PageActionRunner>();

        await tables.SaveAsync(table, NewItem("IS-OK"), null);
        await tables.SaveAsync(table, NewItem("IS-BAD"), null);
        Assert.NotNull(await ItemAsync("IS-BAD", tables, model));
        var notes = await NotesAsync(tables, model);
        Assert.Contains("isolated:IS-OK", notes);
        Assert.DoesNotContain("isolated:IS-BAD", notes);

        var item = NewItem("IS-BUMP");
        await tables.SaveAsync(table, item, null);
        var bump = page.Actions.Single(a => a.Name == "Bump");
        await runner.RunAsync(page, bump, ActionTarget.Record(table, item.SystemId));
        await runner.RunAsync(page, bump, ActionTarget.Record(table, item.SystemId));
        // The second run's subscriber failed: its note is gone, the action's change stays.
        Assert.Equal(2, Get((await ItemAsync("IS-BUMP", tables, model))!, "Qty"));
        notes = await NotesAsync(tables, model);
        Assert.Contains("bumped:1", notes);
        Assert.DoesNotContain("bumped:2", notes);
    }

    [Fact]
    public async Task Collecting_actions_report_every_error_save_nothing_and_offer_fixes()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow), Package);
        var environment = (await PlatformServices.StartAsync(provider)).Default;
        var model = environment.Models.Current;
        var table = model.FindTable(Item)!;
        var page = model.FindPage("Protect.ItemCard")!;
        await using var session = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var runner = session.ServiceProvider.GetRequiredService<PageActionRunner>();
        PageActionMetadata Action(string name) => page.Actions.Single(a => a.Name == name);

        var item = NewItem("CE-1");
        await tables.SaveAsync(table, item, null);
        var notesBefore = (await NotesAsync(tables, model)).Count(n => n == "checked");
        var collected = await Assert.ThrowsAsync<CollectedErrorsException>(() => runner.RunAsync(page, Action("Check"), ActionTarget.Record(table, item.SystemId)));
        Assert.Equal(["Name must have a value.", "Qty must have a value.", "Qty must be one."], collected.Errors.Select(e => e.Message));
        Assert.Equal(["Name", "Qty", "Qty"], collected.Errors.Select(e => e.Field));
        Assert.All(collected.Errors, e => Assert.Equal(item.SystemId, e.Record!.SystemId));
        Assert.Contains(UserErrorCodes.Collected, collected.Message);
        Assert.Equal(notesBefore, (await NotesAsync(tables, model)).Count(n => n == "checked"));

        // The fix runs on its own, reading the record again.
        var error = collected.Errors[2];
        await session.ServiceProvider.GetRequiredService<ErrorFixRunner>().RunAsync(error, Assert.IsType<FixErrorAction>(Assert.Single(error.Actions)));
        Assert.Equal(1, Get((await ItemAsync("CE-1", tables, model))!, "Qty"));

        // The field rules of the action's save report every broken value at once.
        var rules = await Assert.ThrowsAsync<CollectedErrorsException>(() => runner.RunAsync(page, Action("LongNames"), ActionTarget.Record(table, item.SystemId)));
        Assert.Equal(2, rules.Errors.Count);
        Assert.All(rules.Errors, e => Assert.Equal("Name", e.Field));
        Assert.Null(await ItemAsync("L1", tables, model));

        // The same code outside a collecting run stops at the first error.
        Assert.False(ErrorCollector.IsCollecting);
        var first = Assert.Throws<FieldValidationException>(() => item.TestField((string)Get(item, "Name")!, field: "Name"));
        Assert.Equal("Name", first.FieldName);
        Assert.Same(item, first.Error.Record);
    }

    [Fact]
    public async Task NoCommit_actions_refuse_to_commit_midway()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow), Package);
        var environment = (await PlatformServices.StartAsync(provider)).Default;
        var model = environment.Models.Current;
        var page = model.FindPage("Protect.ItemCard")!;
        await using var session = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var runner = session.ServiceProvider.GetRequiredService<PageActionRunner>();
        var tables = session.ServiceProvider.GetRequiredService<TableService>();

        var error = await Assert.ThrowsAsync<PlatformException>(() => runner.RunAsync(page, page.Actions.Single(a => a.Name == "Strict"), ActionTarget.None));
        Assert.Contains(ProtectedExecutionErrors.CommitNotAllowed, error.Message);
        Assert.DoesNotContain("strict", await NotesAsync(tables, model));
    }

    [Fact]
    public async Task ErrorCollector_collects_reports_and_TestField_and_rethrows_a_lone_error_as_is()
    {
        var record = NewItem("EC");
        var collected = await Assert.ThrowsAsync<CollectedErrorsException>(() => ErrorCollector.CollectAsync(async () =>
        {
            Assert.True(ErrorCollector.IsCollecting);
            ErrorCollector.Report("First.");
            record.TestField((int)Get(record, "Qty")!, field: "Qty");
            await ErrorCollector.CollectAsync(() =>
            {
                ErrorCollector.Report("Nested goes to the outer run.");
                return Task.CompletedTask;
            });
            throw new PlatformException("Stops here.");
        }));
        Assert.Equal(["First.", "Qty must have a value.", "Nested goes to the outer run.", "Stops here."], collected.Errors.Select(e => e.Message));
        Assert.False(ErrorCollector.IsCollecting);

        var alone = new PlatformException("Alone.");
        Assert.Same(alone, await Assert.ThrowsAsync<PlatformException>(() => ErrorCollector.CollectAsync(() => throw alone)));
        await ErrorCollector.CollectAsync(() => Task.CompletedTask);
    }

    [Fact]
    public async Task The_API_lists_collected_errors_in_details()
    {
        var http = new DefaultHttpContext();
        http.Response.Body = new MemoryStream();
        var errors = new CollectedErrorsException([new UserError("Line 1 has no hours.") { Field = "Hours" }, new UserError("Line 2 has no project.")]);
        var write = typeof(DotFoundry.Runtime.Api.ApiService).GetMethod("TryWriteErrorAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.True(await (Task<bool>)write.Invoke(null, [http, errors])!);
        Assert.Equal(StatusCodes.Status400BadRequest, http.Response.StatusCode);
        http.Response.Body.Position = 0;
        using var json = await JsonDocument.ParseAsync(http.Response.Body);
        var error = json.RootElement.GetProperty("error");
        Assert.Equal("ValidationFailed", error.GetProperty("code").GetString());
        var details = error.GetProperty("details").EnumerateArray().ToList();
        Assert.Equal(2, details.Count);
        Assert.Equal("Hours", details[0].GetProperty("target").GetString());
        Assert.Equal("Line 2 has no project.", details[1].GetProperty("message").GetString());
        Assert.False(details[1].TryGetProperty("target", out _));
    }
}
