using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Pages;
using DotFoundry.Tables;
using DotFoundry.Testing;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Una extensión compilada en la prueba con un asistente y un diario por usuario.</summary>
public sealed class WizardsTestEnvironment : DotFoundryTestEnvironment
{
    public const string Source = """
        [Table("wz_state", Type = TableType.Virtual)] public class SetupState : TableEntity
        {
            [MaxLength(20), Field("name")] public string Name { get; set; } = "";
            [Field("count")] public int Count { get; set; } = 1;
            [Field("advanced")] public bool Advanced { get; set; }
            [MaxLength(40), Field("note")] public string Note { get; set; } = "";
        }

        [Table("wz_config")] public class Config : TableEntity
        {
            [Key, MaxLength(10), Field("code")] public string Code { get; set; } = "";
            [MaxLength(20), Field("name")] public string Name { get; set; } = "";
            [Field("count")] public int Count { get; set; }
        }

        [Table("wz_log")] public class Log : TableEntity
        {
            [Key, AutoIncrement, Field("entry_no")] public int EntryNo { get; set; }
            [MaxLength(40), Field("text")] public string Text { get; set; } = "";
        }

        [Page] public class SetupWizard : WizardPage<SetupState>
        {
            protected override void Build(WizardBuilder<SetupState> wizard)
            {
                wizard.Step("Welcome", s => s.Text("Hello."));
                wizard.Step("Basics", s =>
                {
                    s.Field(x => x.Name); s.Field(x => x.Count); s.Field(x => x.Advanced);
                    s.Validate(x => x.Count < 1 ? "Count at least one." : null);
                });
                wizard.Step("Advanced", s => { s.Field(x => x.Note); s.When(x => x.Advanced); });
            }

            protected override async System.Threading.Tasks.Task OnOpenAsync(SetupState state, WizardContext context)
            {
                if (await context.Data.FindAsync<Config>("MAIN") is { } config) state.Name = config.Name;
                context.Data.Add(new Log { Text = "open" });
                await context.Data.SaveChangesAsync();
            }

            protected override async System.Threading.Tasks.Task OnNextAsync(string step, SetupState state, WizardContext context)
            {
                context.Data.Add(new Log { Text = "next " + step });
                await context.Data.SaveChangesAsync();
                if (step == "Basics" && state.Name == "TAKEN") throw new PlatformException("That name is taken.");
            }

            protected override async System.Threading.Tasks.Task FinishAsync(SetupState state, WizardContext context)
            {
                var config = await context.Data.FindAsync<Config>("MAIN");
                if (config is null) { config = new Config { Code = "MAIN" }; context.Data.Add(config); }
                config.Name = state.Name;
                config.Count = state.Count;
                await context.Data.SaveChangesAsync();
                if (state.Note == "FAIL") throw new PlatformException("Finish failed.");
                context.Message("Done.");
            }
        }

        [Table("wz_batch")] public class JournalBatch : TableEntity
        {
            [Key, MaxLength(10), Field("name")] public string Name { get; set; } = "";
        }

        [Table("wz_line")] public class JournalLine : TableEntity
        {
            [Key, MaxLength(10), Field("batch_name"), TableRelation(typeof(JournalBatch))] public string BatchName { get; set; } = "";
            [Key, AutoIncrement, Field("line_no")] public int LineNo { get; set; }
            [MaxLength(50), Field("owner"), UserCode] public string Owner { get; set; } = "";
            [Field("amount")] public decimal Amount { get; set; }
        }

        [Page] public class Journal : WorksheetPage<JournalLine>
        {
            protected override void Build(WorksheetBuilder<JournalLine> sheet)
            {
                sheet.Batch<JournalBatch>(l => l.BatchName, createDefault: "DEFAULT");
                sheet.PerUser(l => l.Owner);
                sheet.Column(l => l.Amount).Total();
                sheet.NewLine(l => l.Amount = 5);
            }

            [PageAction("Post")]
            public async System.Threading.Tasks.Task Post(ActionContext<JournalLine> context)
            {
                var lines = System.Linq.Enumerable.ToList(context.Batch);
                context.Message($"{context.BatchKey}: {lines.Count} line(s), {System.Linq.Enumerable.Sum(lines, l => l.Amount)}");
                foreach (var line in lines) context.Data.Remove(line);
                await context.Data.SaveChangesAsync();
            }
        }

        [Page] public class LogList : ListPage<Log> { protected override void Build(ListBuilder<Log> list) { list.Column(l => l.Text); } }
        [Page] public class ConfigList : ListPage<Config> { protected override void Build(ListBuilder<Config> list) { list.Column(c => c.Code); } }
        [Page] public class BatchList : ListPage<JournalBatch> { protected override void Build(ListBuilder<JournalBatch> list) { list.Column(b => b.Name); } }
        """;

    public static readonly System.Reflection.Assembly Assembly = DynamicAssembly.Compile("kit.wizards", Source, "Kit.Wizards");

    protected override void Configure(DotFoundryTestOptions options) => options.AddExtension(Assembly);
}

/// <summary>
/// Asistentes y diarios (03/12/2026, punto 4.5 del repaso): el estado en memoria, abrir y «Next» que se revierten,
/// «Finish» que confirma (o nada si falla), los pasos con <c>When</c>, el lote por defecto, las líneas nuevas, el último lote
/// de cada usuario, <c>ActionContext.Batch</c> y los errores del compilador <c>DF0220</c>–<c>DF0224</c>.
/// </summary>
public class WizardsAndWorksheetsTests(WizardsTestEnvironment env) : IClassFixture<WizardsTestEnvironment>
{
    private static PageMetadata PageOf(TestSession session, string name) => session.Environment.Model.Pages.Single(p => p.ClrType.Name == name);
    private static object? Get(object row, string property) => row.GetType().GetProperty(property)!.GetValue(row);
    private static void Set(object row, string property, object? value) => row.GetType().GetProperty(property)!.SetValue(row, value);

    private static async Task<IReadOnlyList<TableEntity>> Rows(TestSession session, string table, params ListFilter[] filters)
    {
        var tables = session.Services.GetRequiredService<TableService>();
        return (await tables.ListAsync(session.Environment.Model.FindTable(WizardsTestEnvironment.Assembly.GetType(table)!)!, new ListQuery { Filters = filters }, count: false)).Items;
    }

    [Fact]
    public async Task A_wizard_runs_its_steps_and_only_Finish_writes()
    {
        await using var session = env.Admin;
        var runner = session.Services.GetRequiredService<WizardRunner>();
        var page = PageOf(session, "SetupWizard");
        var logs = (await Rows(session, "Log")).Count;
        // El estado no tiene origen (no es una tabla virtual que se lee) y aun así la página se abre.
        Assert.True(session.Services.GetRequiredService<TableService>().CanOpen(page));

        var state = await runner.OpenAsync(page, [new ListFilter("Name", ListOperator.Equals, "FIRST")]);
        Assert.Equal("FIRST", Get(state, "Name"));
        Assert.Equal(1, Get(state, "Count"));
        // Sin Advanced, el último paso no se muestra.
        Assert.Equal(["Welcome", "Basics"], WizardRunner.Steps(page, state).Select(s => s.Caption));
        Set(state, "Advanced", true);
        Assert.Equal(3, WizardRunner.Steps(page, state).Count);

        var basics = WizardRunner.Steps(page, state)[1];
        Set(state, "Count", 0);
        var invalid = await Assert.ThrowsAsync<PlatformException>(() => runner.NextAsync(page, basics, state));
        Assert.Equal("Count at least one.", invalid.Message);
        Set(state, "Count", 3);
        Set(state, "Name", "TAKEN");
        var taken = await Assert.ThrowsAsync<PlatformException>(() => runner.NextAsync(page, basics, state));
        Assert.Equal("That name is taken.", taken.Message);
        Set(state, "Name", "SECOND");
        await runner.NextAsync(page, basics, state);
        // Abrir y «Next» escribieron en el registro y se revirtieron.
        Assert.Equal(logs, (await Rows(session, "Log")).Count);

        // Un Finish que lanza no deja nada; el bueno escribe y devuelve su mensaje.
        Set(state, "Note", "FAIL");
        var failed = await Assert.ThrowsAsync<PlatformException>(() => runner.FinishAsync(page, state));
        Assert.Equal("Finish failed.", failed.Message);
        Assert.Empty(await Rows(session, "Config"));
        Set(state, "Note", "");
        var outcome = await runner.FinishAsync(page, state);
        Assert.Equal(["Done."], outcome.Messages);
        var config = Assert.Single(await Rows(session, "Config"));
        Assert.Equal("SECOND", Get(config, "Name"));
        Assert.Equal(3, Get(config, "Count"));

        // Al volver a abrirlo, OnOpenAsync lee lo guardado.
        Assert.Equal("SECOND", Get(await runner.OpenAsync(page), "Name"));
    }

    [Fact]
    public async Task A_worksheet_creates_its_default_batch_fills_new_lines_and_posts_a_batch()
    {
        await using var session = env.Admin;
        var sheets = session.Services.GetRequiredService<WorksheetService>();
        var tables = session.Services.GetRequiredService<TableService>();
        var page = PageOf(session, "Journal");

        Assert.Equal(["DEFAULT"], await sheets.BatchesAsync(page, session.Environment.Model));
        var other = (TableEntity)Activator.CreateInstance(WizardsTestEnvironment.Assembly.GetType("JournalBatch")!)!;
        Set(other, "Name", "OTHER");
        await tables.SaveAsync(session.Environment.Model.FindTable(other.GetType())!, other, null);
        Assert.Equal(["DEFAULT", "OTHER"], await sheets.BatchesAsync(page, session.Environment.Model));

        async Task AddLine(string batch, decimal amount, string? owner = null)
        {
            var line = EntityTools.New(page.Table);
            sheets.Prepare(page, line, batch);
            Assert.Equal(batch, Get(line, "BatchName"));
            Assert.Equal(session.User.UserCode, Get(line, "Owner"));
            Assert.Equal(5m, Get(line, "Amount"));
            Set(line, "Amount", amount);
            if (owner is not null) Set(line, "Owner", owner);
            await tables.SaveAsync(page.Table, line, null);
        }
        await AddLine("DEFAULT", 10);
        await AddLine("DEFAULT", 2.5m);
        await AddLine("OTHER", 99);
        await AddLine("DEFAULT", 50, owner: "SOMEONE");

        // El último lote de cada usuario.
        Assert.Null(await sheets.LastBatchAsync(page));
        await sheets.RememberAsync(page, "OTHER");
        await sheets.RememberAsync(page, "DEFAULT");
        Assert.Equal("DEFAULT", await sheets.LastBatchAsync(page));

        // «Post» recibe las líneas del lote y del usuario, nada más.
        var runner = session.Services.GetRequiredService<PageActionRunner>();
        var post = page.Actions.Single(a => a.Name == "Post");
        var outcome = await runner.RunAsync(page, post, ActionTarget.None with { Batch = WorksheetService.Filters(page, "DEFAULT"), BatchKey = "DEFAULT" });
        Assert.Equal(["DEFAULT: 2 line(s), 12.5"], outcome.Messages);
        var left = await Rows(session, "JournalLine");
        Assert.Equal([50m, 99m], left.Select(l => (decimal)Get(l, "Amount")!).Order());
    }

    [Theory]
    [InlineData("""
        [Table("s")] public class S : TableEntity { [Key, MaxLength(5), Field("no")] public string No { get; set; } = ""; }
        [Page] public class W : WizardPage<S>
        {
            protected override void Build(WizardBuilder<S> w) { w.Step("One", s => s.Text("Hi")); }
            protected override System.Threading.Tasks.Task FinishAsync(S s, WizardContext c) => System.Threading.Tasks.Task.CompletedTask;
        }
        """, "DF0220", "not a virtual table")]
    [InlineData("""
        [Table("s", Type = TableType.Virtual)] public class S : TableEntity { [MaxLength(5), Field("no")] public string No { get; set; } = ""; }
        public class SSource : TableSource<S> { }
        [Page] public class W : WizardPage<S>
        {
            protected override void Build(WizardBuilder<S> w) { w.Step("One", s => s.Text("Hi")); }
            protected override System.Threading.Tasks.Task FinishAsync(S s, WizardContext c) => System.Threading.Tasks.Task.CompletedTask;
        }
        """, "DF0220", "has a TableSource")]
    [InlineData("""
        [Table("s", Type = TableType.Virtual)] public class S : TableEntity { [MaxLength(5), Field("no")] public string No { get; set; } = ""; }
        [Page] public class W : WizardPage<S>
        {
            protected override void Build(WizardBuilder<S> w) { w.Step("One", s => s.Text("Hi")); w.Step("one", s => s.Text("Again")); }
            protected override System.Threading.Tasks.Task FinishAsync(S s, WizardContext c) => System.Threading.Tasks.Task.CompletedTask;
        }
        """, "DF0221", "two steps called")]
    [InlineData("""
        [Table("s", Type = TableType.Virtual)] public class S : TableEntity { [MaxLength(5), Field("no")] public string No { get; set; } = ""; }
        [Page] public class W : WizardPage<S>
        {
            protected override void Build(WizardBuilder<S> w) { w.Step("One", s => s.Field(x => x.No)); w.Step("Two", s => s.Field(x => x.No)); }
            protected override System.Threading.Tasks.Task FinishAsync(S s, WizardContext c) => System.Threading.Tasks.Task.CompletedTask;
        }
        """, "DF0222", "twice")]
    [InlineData("""
        [Table("b")] public class B : TableEntity { [Key, MaxLength(5), Field("name")] public string Name { get; set; } = ""; }
        [Table("l")] public class L : TableEntity
        {
            [Key, AutoIncrement, Field("line_no")] public int LineNo { get; set; }
            [MaxLength(5), Field("batch"), TableRelation(typeof(B))] public string Batch { get; set; } = "";
        }
        [Page] public class J : WorksheetPage<L> { protected override void Build(WorksheetBuilder<L> s) { s.Batch<B>(l => l.Batch); s.Column(l => l.LineNo); } }
        """, "DF0223", "not a key field")]
    [InlineData("""
        [Table("b")] public class B : TableEntity { [Key, MaxLength(5), Field("name")] public string Name { get; set; } = ""; }
        [Table("l")] public class L : TableEntity
        {
            [Key, MaxLength(5), Field("batch"), TableRelation(typeof(B))] public string Batch { get; set; } = "";
            [Key, Field("line_no")] public int LineNo { get; set; }
            [MaxLength(5), Field("owner")] public string Owner { get; set; } = "";
        }
        [Page] public class J : WorksheetPage<L> { protected override void Build(WorksheetBuilder<L> s) { s.Batch<B>(l => l.Batch); s.PerUser(l => l.Owner); s.Column(l => l.Owner); } }
        """, "DF0224", "not a [UserCode] field")]
    public void Rejects_bad_wizards_and_worksheets(string source, string code, string message)
    {
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.wizardsbad", source)));
        Assert.Contains(error.Errors, e => e.Code == code && e.Message.Contains(message));
    }

    [Fact]
    public void Compiles_a_wizard_and_a_worksheet()
    {
        var model = MetadataCompiler.Compile(WizardsTestEnvironment.Assembly);
        var wizard = model.Pages.Single(p => p.ClrType.Name == "SetupWizard");
        Assert.Equal(PageKind.Wizard, wizard.Kind);
        Assert.Equal(["Welcome", "Basics", "Advanced"], wizard.Layout.Wizard!.Steps.Select(s => s.Caption));
        var journal = model.Pages.Single(p => p.ClrType.Name == "Journal");
        Assert.Equal(PageKind.Worksheet, journal.Kind);
        Assert.Equal("BatchName", WorksheetService.BatchField(journal)!.Key);
        Assert.Equal("DEFAULT", journal.Layout.Worksheet!.CreateDefault);
    }
}
