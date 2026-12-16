using Acme.Customers;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Actions;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Page actions: how they are discovered and validated in the metadata and how the runtime runs them.
/// </summary>
public class PageActionTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly MetadataModel Model = MetadataCompiler.Compile(typeof(Customer).Assembly);
    private static PageMetadata List => Model.FindPage(typeof(CustomerList).FullName!)!;
    private static PageMetadata Card => Model.FindPage(typeof(CustomerCard).FullName!)!;
    private TableMetadata Table => Model.Table(typeof(Customer));

    public async ValueTask InitializeAsync()
    {
        if (!pg.IsAvailable) return;
        await using var context = pg.CreateContext(Model);
        await pg.Synchronizer(context).SynchronizeAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public void Sample_actions_are_compiled_with_their_scope_and_area()
    {
        Assert.Equal(["Block", "Unblock", "RaiseCreditLimit", "ClearCreditLimit", "Statistics", "OpenScrollList", "OpenNetwork"], List.Actions.Select(a => a.Name));

        var block = List.FindAction("Block")!;
        Assert.Equal("Block", block.Caption);
        Assert.Equal("ban", block.Icon);
        Assert.True(block.Promoted);
        Assert.True(block.Destructive);
        Assert.Equal(ActionScope.Selection, block.Scope);
        Assert.Equal(ActionArea.Process, block.Area);
        Assert.Equal([ActionParameter.Selected, ActionParameter.Context], block.Parameters);
        Assert.False(block.IsExtension);

        Assert.Equal("Credit", List.FindAction("RaiseCreditLimit")!.Group);
        Assert.Equal(ActionScope.Page, List.FindAction("Statistics")!.Scope);
        Assert.Equal(ActionArea.Reports, List.FindAction("Statistics")!.Area);
        Assert.Equal(ActionArea.Navigation, List.FindAction("OpenScrollList")!.Area);

        Assert.Equal(ActionScope.Record, Card.FindAction("ToggleBlocked")!.Scope);
        Assert.Empty(Model.FindPage(typeof(CustomerScrollList).FullName!)!.Actions);
    }

    [Fact]
    public void ExtendsPage_adds_actions_from_another_class_and_extension()
    {
        // A class from another extension adds an action to CustomerList (the Fabrikam sample does it with its own
        // list).
        var assembly = DynamicAssembly.Compile("t.pageext", """
            [ExtendsPage(typeof(Acme.Customers.CustomerList))]
            public class CustomerListMore { [PageAction("More", Icon = "plus")] public void More(System.Linq.IQueryable<Acme.Customers.Customer> selected) { } }
            """);
        var model = MetadataCompiler.Compile(typeof(Customer).Assembly, assembly);
        var actions = model.FindPage(typeof(CustomerList).FullName!)!.Actions;
        Assert.Equal(List.Actions.Count + 1, actions.Count);
        var action = actions[^1];
        Assert.Equal("More", action.Name);
        Assert.True(action.IsExtension);
        Assert.Equal(ActionScope.Selection, action.Scope);
        Assert.Equal("CustomerListMore", action.TargetType.Name);
        Assert.Equal("Acme.Customers.CustomerList", action.TargetType.GetCustomAttributes(typeof(ExtendsPageAttribute), false).Cast<ExtendsPageAttribute>().Single().PageType.FullName);
    }

    [Fact]
    public void Wrong_signature_is_DF0011()
    {
        var assembly = DynamicAssembly.Compile("t.actions", """
            [Table("thing")] public class Thing : TableEntity { [Field("no")] public string No { get; set; } = ""; }
            [Page] public class ThingList : ListPage<Thing>
            {
                protected override void Build(ListBuilder<Thing> list) => list.Column(t => t.No);
                [PageAction("Bad")] public void Bad(int howMany) { }
                [PageAction("Static")] public static void Static() { }
                [PageAction("Returns")] public int Returns() => 1;
                [PageAction("Icon", Icon = "Not An Icon")] public void Icon() { }
            }
            """);
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors;
        Assert.Equal(4, errors.Count);
        Assert.Equal(3, errors.Count(e => e.Code == MetadataErrorCodes.InvalidAction));
        Assert.Contains(errors, e => e.Message.Contains("Int32"));
        Assert.Contains(errors, e => e.Code == MetadataErrorCodes.UnknownIcon && e.Message.Contains("Not An Icon"));
    }

    [Fact]
    public void Extending_a_missing_page_is_DF0012()
    {
        var assembly = DynamicAssembly.Compile("t.extends", """
            [Table("thing")] public class Thing : TableEntity { [Field("no")] public string No { get; set; } = ""; }
            [ExtendsPage(typeof(string))] public class Nope { [PageAction("X")] public void X() { } }
            """);
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors.Single();
        Assert.Equal(MetadataErrorCodes.ExtendsUnknownPage, error.Code);
    }

    [Fact]
    public void Enabled_depends_on_scope_and_rows()
    {
        var none = ActionTarget.None;
        var one = ActionTarget.Record(Table, Guid.NewGuid());
        var many = new ActionTarget([], 3);
        Assert.False(PageActionRunner.IsEnabled(List.FindAction("Block")!, none));
        Assert.True(PageActionRunner.IsEnabled(List.FindAction("Block")!, one));
        Assert.True(PageActionRunner.IsEnabled(List.FindAction("Block")!, many));
        Assert.True(PageActionRunner.IsEnabled(Card.FindAction("ToggleBlocked")!, one));
        Assert.False(PageActionRunner.IsEnabled(Card.FindAction("ToggleBlocked")!, many));
        Assert.True(PageActionRunner.IsEnabled(List.FindAction("Statistics")!, none));
    }

    [Fact]
    public async Task Selection_action_changes_the_rows_and_commits()
    {
        pg.SkipIfUnavailable();
        var (service, runner) = Services();
        var a = await service.SaveAsync(Table, new Customer { No = "A001", Name = "A" }, null);
        var b = await service.SaveAsync(Table, new Customer { No = "A002", Name = "B" }, null);
        var c = await service.SaveAsync(Table, new Customer { No = "A003", Name = "C" }, null);

        var outcome = await runner.RunAsync(List, List.FindAction("Block")!, ActionTarget.Rows(Table, [a.Entity.SystemId, b.Entity.SystemId]));

        Assert.Equal(["2 customer(s) blocked."], outcome.Messages);
        Assert.Empty(outcome.Opens);
        Assert.True(((Customer)(await service.FindAsync(Table, a.Entity.SystemId))!.Entity).Blocked);
        Assert.True(((Customer)(await service.FindAsync(Table, b.Entity.SystemId))!.Entity).Blocked);
        Assert.False(((Customer)(await service.FindAsync(Table, c.Entity.SystemId))!.Entity).Blocked, "the unselected row does not change");
    }

    [Fact]
    public async Task Failing_action_rolls_back_everything()
    {
        pg.SkipIfUnavailable();
        var (service, runner) = Services();
        var ok = await service.SaveAsync(Table, new Customer { No = "R001", Name = "Fine", CreditLimit = 500 }, null);
        var blocked = await service.SaveAsync(Table, new Customer { No = "R002", Name = "Blocked", CreditLimit = 500, Blocked = true }, null);

        var error = await Assert.ThrowsAsync<PlatformException>(() =>
            runner.RunAsync(List, List.FindAction("ClearCreditLimit")!, ActionTarget.Rows(Table, [ok.Entity.SystemId, blocked.Entity.SystemId])));

        Assert.Contains("R002 is blocked", error.Message);
        Assert.Equal(500, ((Customer)(await service.FindAsync(Table, ok.Entity.SystemId))!.Entity).CreditLimit);
    }

    [Fact]
    public async Task Record_action_gets_the_tracked_row_and_navigation_is_collected()
    {
        pg.SkipIfUnavailable();
        var (service, runner) = Services();
        var saved = await service.SaveAsync(Table, new Customer { No = "T001", Name = "Toggle" }, null);

        var outcome = await runner.RunAsync(Card, Card.FindAction("ToggleBlocked")!, ActionTarget.Record(Table, saved.Entity.SystemId));
        Assert.Equal(["Toggle is now blocked."], outcome.Messages);
        Assert.True(((Customer)(await service.FindAsync(Table, saved.Entity.SystemId))!.Entity).Blocked);

        var open = await runner.RunAsync(Card, Card.FindAction("OpenList")!, ActionTarget.Record(Table, saved.Entity.SystemId));
        var request = Assert.Single(open.Opens);
        Assert.Equal(typeof(CustomerList), request.PageType);
        Assert.Null(request.SystemId);

        var missing = await Assert.ThrowsAsync<PlatformException>(() => runner.RunAsync(Card, Card.FindAction("ToggleBlocked")!, ActionTarget.Record(Table, Guid.NewGuid())));
        Assert.Contains("no longer exists", missing.Message);
    }

    [Fact]
    public async Task Record_action_needs_exactly_one_row_and_authorizer_can_deny()
    {
        pg.SkipIfUnavailable();
        var (_, runner) = Services();
        await Assert.ThrowsAsync<PlatformException>(() => runner.RunAsync(Card, Card.FindAction("ToggleBlocked")!, new ActionTarget([], 2)));

        var (_, denied) = Services(new DenyEverything());
        Assert.False(await denied.IsAllowedAsync(List, List.FindAction("Statistics")!));
        await Assert.ThrowsAsync<ActionNotAllowedException>(() => denied.RunAsync(List, List.FindAction("Statistics")!, ActionTarget.None));
    }

    [Fact]
    public async Task Page_action_queries_the_whole_table()
    {
        pg.SkipIfUnavailable();
        var (service, runner) = Services();
        await service.SaveAsync(Table, new Customer { No = "P001", Name = "P", CreditLimit = 10, Blocked = true }, null);
        var outcome = await runner.RunAsync(List, List.FindAction("Statistics")!, ActionTarget.None);
        var message = Assert.Single(outcome.Messages);
        Assert.Matches(@"^\d+ customers, \d+ blocked, ", message);
    }

    private (TableService, PageActionRunner) Services(IPageActionAuthorizer? authorizer = null)
    {
        var factory = new Factory(pg, Model);
        return (new TableService(factory, TimeProvider.System), new PageActionRunner(factory, new DevelopmentUser(), authorizer ?? new AllowAllActions(), TimeProvider.System));
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }

    private sealed class DenyEverything : IPageActionAuthorizer
    {
        public ValueTask<bool> IsAllowedAsync(PageMetadata page, PageActionMetadata action, ICurrentUser user, CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
    }
}
