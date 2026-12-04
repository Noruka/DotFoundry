using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Actions;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Acciones que piden datos (punto 5): las opciones son una fila de una tabla virtual que el usuario rellena (<c>DF0112</c>).</summary>
public class ActionOptionsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Source = """
        [Table("ticket")] public class Ticket : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [MaxLength(200), Field("reason")] public string Reason { get; set; } = "";
            [Field("priority")] public int Priority { get; set; }
        }

        [Table("reject_options", Type = TableType.Virtual)] public class RejectOptions : TableEntity
        {
            [MaxLength(200), Field("reason")] public string Reason { get; set; } = "";
            [Field("priority")] public int Priority { get; set; } = 3;

            public override void OnValidate(string fieldName)
            {
                if (fieldName == nameof(Priority) && Priority is < 1 or > 5) throw new PlatformException("Priority goes from 1 to 5.");
            }
        }

        [Page] public class TicketList : ListPage<Ticket>
        {
            protected override void Build(ListBuilder<Ticket> list) { list.Column(t => t.No); }

            [PageAction("Reject")]
            public void Reject(System.Linq.IQueryable<Ticket> selected, RejectOptions options)
            {
                if (options.Reason == "") throw new PlatformException("Give a reason.");
                foreach (var ticket in selected) { ticket.Reason = options.Reason; ticket.Priority = options.Priority; }
            }
        }
        """;

    [Fact]
    public void A_virtual_table_parameter_is_the_options()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.opt1", Source));
        var action = model.Pages.Single(p => p.ClrType.Name == "TicketList").FindAction("Reject")!;
        Assert.Equal([ActionParameter.Selected, ActionParameter.Options], action.Parameters);
        Assert.Equal("reject_options", action.Options!.Name);
        Assert.Equal(ActionScope.Selection, action.Scope);
        Assert.Equal(3, PageActionRunner.NewOptions(action.Options).GetType().GetProperty("Priority")!.GetValue(PageActionRunner.NewOptions(action.Options)));
    }

    [Theory]
    [InlineData("Ticket other", "a row of a virtual table")]
    [InlineData("RejectOptions one, RejectOptions two", "at most one set of options")]
    public void Wrong_options_are_WK0112(string parameters, string message)
    {
        var source = Source.Replace("[Table(\"ticket\")] public class Ticket", "[Table(\"other\")] public class Other : TableEntity { [Field(\"no\")] public string No { get; set; } = \"\"; }\n[Table(\"ticket\")] public class Ticket")
            + $$"""
            [ExtendsPage(typeof(TicketList))] public class MoreActions { [PageAction("Wrong")] public void Wrong({{parameters.Replace("Ticket other", "Other other")}}) { } }
            """;
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.opt2", source))).Errors.Single(e => e.Code == MetadataErrorCodes.InvalidActionOptions);
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public async Task The_action_receives_the_options_the_user_filled()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.opt3", Source));
        await using (var context = pg.CreateContext(model))
            await pg.Synchronizer(context).SynchronizeAsync();
        var factory = new Factory(pg, model);
        var tables = new TableService(factory, TimeProvider.System);
        var runner = new PageActionRunner(factory, new DevelopmentUser(), new AllowAllActions(), TimeProvider.System);
        var table = model.Tables.Single(t => t.Name == "ticket");
        var page = model.Pages.Single(p => p.ClrType.Name == "TicketList");
        var action = page.FindAction("Reject")!;
        var row = EntityTools.New(table);
        table.Field("No").SetValue(row, "T1");
        var saved = (await tables.SaveAsync(table, row, null)).Entity;

        // Sin opciones, las de por defecto: el motivo vacío lo rechaza la propia acción.
        await Assert.ThrowsAsync<PlatformException>(() => runner.RunAsync(page, action, ActionTarget.Rows(table, [saved.SystemId])));

        var options = PageActionRunner.NewOptions(action.Options!);
        await EntityTools.ValidateAsync(options, action.Options!.Field("Reason"), "Duplicate", null, default);
        await Assert.ThrowsAsync<PlatformException>(() => EntityTools.ValidateAsync(options, action.Options!.Field("Priority"), 9, null, default));
        await runner.RunAsync(page, action, ActionTarget.Rows(table, [saved.SystemId]), options: options);

        var stored = (await tables.FindAsync(table, saved.SystemId))!.Entity;
        Assert.Equal("Duplicate", table.Field("Reason").GetValue(stored));
        Assert.Equal(3, table.Field("Priority").GetValue(stored));
        // Unas opciones de otro tipo no valen.
        await Assert.ThrowsAsync<ArgumentException>(() => runner.RunAsync(page, action, ActionTarget.Rows(table, [saved.SystemId]), options: stored));
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }
}
