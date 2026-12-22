using Acme.Customers;
using Fabrikam.Vehicles;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Pages;
using DotFoundry.Tables;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Testing;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Acme and Fabrikam (which extends it) installed as in the host, with a Fabrikam service replaced by the test.
/// </summary>
public sealed class FleetTestEnvironment : DotFoundryTestEnvironment
{
    public static readonly DateTimeOffset Start = new(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);

    protected override void Configure(DotFoundryTestOptions options) => options
        .AddExtension<Customer>()
        .AddExtension<Vehicle>()
        .AddCompany("Main")
        .AddCompany("Second")
        .UseClock(new FakeTimeProvider(Start))
        .ReplaceService<IMileageService, FixedMileage>();

    public sealed class FixedMileage : IMileageService
    {
        public decimal Average(IQueryable<Vehicle> vehicles) => 4242;
    }
}

/// <summary>
/// An extension compiled in the test with what the samples lack: per-row Visible/Editable, DelayedInsert on the card and
/// an action with options.
/// </summary>
public sealed class ThingsTestEnvironment : DotFoundryTestEnvironment
{
    public const string Source = """
        [Table("thing")] public class Thing : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [MaxLength(60), Field("name")] public string Name { get; set; } = "";
            [Field("locked")] public bool Locked { get; set; }
            [Field("secret")] public int Secret { get; set; }
            [MaxLength(200), Field("reason")] public string Reason { get; set; } = "";
        }

        [Table("thing_options", Type = TableType.Virtual)] public class ThingOptions : TableEntity
        {
            [MaxLength(200), Field("reason")] public string Reason { get; set; } = "";
        }

        [Page] public class ThingCard : CardPage<Thing>
        {
            protected override void Build(CardBuilder<Thing> card)
            {
                card.Group("General", g => { g.Field(t => t.No); g.Field(t => t.Name).Editable<Thing>(t => !t.Locked); g.Field(t => t.Locked); });
                card.Group("Hidden", g => { g.Field(t => t.Secret); g.Visible(t => t.Locked); });
            }

            [PageAction("Check all", CollectErrors = CollectMode.On)]
            public void CheckAll(Thing thing)
            {
                thing.TestField(thing.Name);
                thing.TestField(thing.Locked);
                thing.Reason = "Checked";
            }
        }

        [Page(DelayedInsert = true)] public class ThingDelayedCard : CardPage<Thing>
        {
            protected override void Build(CardBuilder<Thing> card) => card.Group("General", g => { g.Field(t => t.No); g.Field(t => t.Name); });

            [PageAction("Stamp")]
            public void Stamp(Thing thing) => thing.Reason = "Stamped " + thing.Name;
        }

        [Page] public class ThingDialogCard : CardPage<Thing>
        {
            protected override void Build(CardBuilder<Thing> card)
            {
                card.Group("General", g => { g.Field(t => t.No); g.Field(t => t.Name); g.Field(t => t.Locked).ReadOnly(); });
                card.Group("More", g => g.Field(t => t.Reason));
                card.NewDialog(t => t.Name);
            }
        }

        [Page] public class ThingList : ListPage<Thing>
        {
            protected override void Build(ListBuilder<Thing> list) { list.Column(t => t.No); list.Column(t => t.Name); list.Column(t => t.Reason); }

            [PageAction("Reject")]
            public void Reject(System.Linq.IQueryable<Thing> selected, ThingOptions options)
            {
                foreach (var thing in selected) thing.Reason = options.Reason;
            }
        }
        """;

    public static readonly System.Reflection.Assembly Assembly = DynamicAssembly.Compile("kit.things", Source, "Kit.Things");

    protected override void Configure(DotFoundryTestOptions options) => options.AddExtension(Assembly);
}

/// <summary>
/// The extension test kit (DotFoundry.Testing) over Acme and Fabrikam: environment, sessions, pages, actions,
/// permissions and jobs.
/// </summary>
public class TestingKitTests(FleetTestEnvironment env) : IClassFixture<FleetTestEnvironment>
{
    private static Customer NewCustomer(string no, string name = "Contoso", bool blocked = false) => new() { No = no, Name = name, Blocked = blocked };

    [Fact]
    public async Task The_environment_installs_the_extensions_with_their_lifecycle_and_permission_sets()
    {
        await using var admin = env.Admin;
        // Fabrikam's per-company installation seeds a vehicle in each company.
        Assert.Equal("DEMO-001", Assert.Single(await admin.ListAsync<Vehicle>()).Plate);
        await using var second = env.Session(company: "Second");
        Assert.Single(await second.ListAsync<Vehicle>());
        Assert.Contains(env.Model.PermissionSets, p => p.Code == "FLEET");
        Assert.Equal("Main", env.DefaultCompany);
    }

    [Fact]
    public async Task A_card_validates_each_field_and_writes_only_when_leaving()
    {
        await using var session = env.Admin;
        var customer = await session.InsertAsync(NewCustomer("K-CARD"));
        var card = await session.OpenCardAsync<CustomerCard>(customer);

        await card.SetAsync((Customer c) => c.Name, "Renamed");
        Assert.True(card.IsDirty);
        Assert.Equal("Contoso", (await session.FindAsync<Customer>(c => c.No == "K-CARD"))!.Name);   // not written yet

        var rejected = await Assert.ThrowsAsync<FieldValidationException>(() => card.SetAsync((Customer c) => c.CreditLimit, -5m));
        Assert.Contains("cannot be negative", rejected.Message);
        Assert.True(card.FieldErrors.ContainsKey(nameof(Customer.CreditLimit)));

        await card.SetAsync((Customer c) => c.CreditLimit, 2500m);
        await card.CloseAsync();
        Assert.False(card.IsDirty);
        var saved = (await session.FindAsync<Customer>(c => c.No == "K-CARD"))!;
        Assert.Equal(("Renamed", 2500m), (saved.Name, saved.CreditLimit));
        Assert.Equal("Renamed", card.Get((Customer c) => c.Name));
    }

    [Fact]
    public async Task Subscribers_of_another_extension_run_on_validate_and_their_fields_are_on_the_page()
    {
        await using var session = env.Admin;
        var card = await session.OpenCardAsync<CustomerCard>(await session.InsertAsync(NewCustomer("K-FLEET")));

        // Fabrikam's OnAfterValidate: more than 20 % requires a fleet manager.
        await Assert.ThrowsAsync<FieldValidationException>(() => card.SetAsync("CustomerFleet.FleetDiscount", 25m));
        await card.SetAsync("FleetManager", "Eva");
        await card.SetAsync("CustomerFleet.FleetDiscount", 25m);
        await card.CloseAsync();
        Assert.Equal(25m, card.RecordAs<Customer>().Extension<CustomerFleet>().FleetDiscount);
    }

    [Fact]
    public async Task A_new_card_is_inserted_when_its_key_is_complete()
    {
        await using var session = env.Admin;
        var card = await session.OpenNewAsync<CustomerCard>();
        await card.SetAsync((Customer c) => c.Name, "Fresh");
        Assert.True(card.IsNew);
        await card.SetAsync((Customer c) => c.No, "K-NEW");
        Assert.False(card.IsNew);
        Assert.Equal("Fresh", (await session.FindAsync<Customer>(c => c.No == "K-NEW"))!.Name);
        // Once inserted, changing the key renames the row on write.
        Assert.True(card.Field((Customer c) => c.No).IsEditable);
        await card.SetAsync((Customer c) => c.No, "K-OTHER");
        await card.CloseAsync();
        Assert.Null(await session.FindAsync<Customer>(c => c.No == "K-NEW"));
        Assert.Equal("Fresh", (await session.FindAsync<Customer>(c => c.No == "K-OTHER"))!.Name);
        Assert.Equal("K-OTHER", card.Get((Customer c) => c.No));
    }

    [Fact]
    public async Task Card_actions_save_first_and_reread_the_row()
    {
        await using var session = env.Admin;
        var card = await session.OpenCardAsync<CustomerCard>(await session.InsertAsync(NewCustomer("K-ACT")));
        await card.SetAsync((Customer c) => c.Name, "Before action");

        var result = await card.InvokeAsync(nameof(CustomerCard.ToggleBlocked));

        Assert.Equal(["Before action is now blocked."], result.Messages);
        Assert.True(card.RecordAs<Customer>().Blocked);
        Assert.False(card.IsDirty);

        // The navigation the action requested opens as another test page.
        var list = await (await card.InvokeAsync(nameof(CustomerCard.OpenList))).OpenAsync<CustomerList>();
        Assert.Contains(list.RowsAs<Customer>(), c => c.No == "K-ACT");
    }

    [Fact]
    public async Task Hidden_disabled_unknown_and_not_editable_are_errors_of_the_test()
    {
        await using var session = env.Admin;
        var card = await session.OpenCardAsync<CustomerCard>(await session.InsertAsync(NewCustomer("K-ERR")));

        Assert.Equal(DotFoundryTestErrors.ActionUnavailable, (await Assert.ThrowsAsync<DotFoundryTestException>(() => card.InvokeAsync(nameof(CustomerCard.HiddenByBoolean)))).Code);
        Assert.Equal(DotFoundryTestErrors.ActionUnavailable, (await Assert.ThrowsAsync<DotFoundryTestException>(() => card.InvokeAsync(nameof(CustomerCard.DisabledByBoolean)))).Code);
        Assert.Equal(DotFoundryTestErrors.ActionUnavailable, (await Assert.ThrowsAsync<DotFoundryTestException>(() => card.InvokeAsync("Nope"))).Code);
        Assert.Equal(DotFoundryTestErrors.FieldNotOnPage, (await Assert.ThrowsAsync<DotFoundryTestException>(() => card.SetAsync("Nope", 1))).Code);
        Assert.Equal(DotFoundryTestErrors.FieldNotEditable, (await Assert.ThrowsAsync<DotFoundryTestException>(() => card.SetAsync((Customer c) => c.Balance, 1m))).Code);
        Assert.Equal(DotFoundryTestErrors.PageUnknown, (await Assert.ThrowsAsync<DotFoundryTestException>(() => session.OpenListAsync<CustomerCard>())).Code);
        Assert.Equal(DotFoundryTestErrors.RecordNotFound, (await Assert.ThrowsAsync<DotFoundryTestException>(() => session.OpenCardAsync<CustomerCard>(Guid.NewGuid()))).Code);
    }

    [Fact]
    public async Task A_list_filters_selects_and_runs_actions_on_the_selection()
    {
        await using var session = env.Admin;
        await session.InsertAsync([NewCustomer("K-L1", blocked: true), NewCustomer("K-L2", blocked: true), NewCustomer("K-L3")]);

        var list = await session.OpenListAsync<CustomerList>("No=K-L*", "Blocked=Yes");
        Assert.Equal(["K-L1", "K-L2"], list.RowsAs<Customer>().Select(c => c.No).Order());

        // A selection action with no selected rows is disabled.
        Assert.Equal(DotFoundryTestErrors.ActionUnavailable, (await Assert.ThrowsAsync<DotFoundryTestException>(() => list.InvokeAsync(nameof(CustomerList.Unblock)))).Code);

        await list.Select<Customer>(c => c.No == "K-L1").InvokeAsync(nameof(CustomerList.Unblock));
        Assert.Equal(["K-L2"], list.RowsAs<Customer>().Select(c => c.No));   // the list is reread with its filters

        await list.SelectAll().InvokeAsync(nameof(CustomerList.Unblock));
        Assert.Empty(list.Rows);

        var statistics = await list.InvokeAsync(nameof(CustomerList.Statistics));
        Assert.Matches(@"^\d+ customers, \d+ blocked, ", Assert.Single(statistics.Messages));
    }

    [Fact]
    public async Task A_part_is_the_lines_of_the_card()
    {
        await using var session = env.Admin;
        var customer = await session.InsertAsync(NewCustomer("K-PART"));
        await session.InsertAsync(new CustomerContact { CustomerNo = "K-PART", Name = "Ann" });
        await session.InsertAsync(new CustomerContact { CustomerNo = "K-OTHER", Name = "Bob" });

        var card = await session.OpenCardAsync<CustomerCard>(customer);
        var contacts = await card.PartAsync<CustomerContactsPart>();
        Assert.Equal(["Ann"], contacts.RowsAs<CustomerContact>().Select(c => c.Name));
    }

    [Fact]
    public async Task Permission_sets_limit_what_a_session_can_do()
    {
        await using (var admin = env.Admin)
            await admin.InsertAsync(NewCustomer("K-PERM"));
        await using var ana = env.Session("ana", permissionSets: "FLEET");
        Assert.Equal("ANA", ana.User.UserCode);

        // FLEET reads customers but does not modify them: Block requires Modify and the card does not allow writing.
        var list = await ana.OpenListAsync<CustomerList>("No=K-PERM");
        var denied = await Assert.ThrowsAsync<DotFoundryTestException>(() => list.Select<Customer>(_ => true).InvokeAsync(nameof(CustomerList.Block)));
        Assert.Equal(DotFoundryTestErrors.ActionDenied, denied.Code);
        var card = await ana.OpenCardAsync<CustomerCard>(list.Rows.Single());
        Assert.Equal(DotFoundryTestErrors.ActionDenied, (await Assert.ThrowsAsync<DotFoundryTestException>(() => card.SetAsync((Customer c) => c.Name, "No"))).Code);
        await Assert.ThrowsAsync<DotFoundry.Security.PermissionDeniedException>(() => ana.InsertAsync(NewCustomer("K-PERM2")));

        // Its vehicles it can, and the Fabrikam service the test replaced reaches the action.
        var vehicles = await ana.OpenListAsync<VehicleList>();
        Assert.Equal(["Average mileage: 4,242 km."], (await vehicles.InvokeAsync("AverageMileage")).Messages);
        Assert.Throws<ArgumentException>(() => env.Session("eva", permissionSets: "NOPE"));
    }

    [Fact]
    public async Task Jobs_and_integration_events_reach_the_extension()
    {
        await using var session = env.Session(company: "Second");
        var before = Assert.Single(await session.ListAsync<Vehicle>()).Mileage;
        await session.RunJobAsync<AddDailyMileageJob>(new Dictionary<string, string> { ["km"] = "50" });
        Assert.Equal(before + 50, Assert.Single(await session.ListAsync<Vehicle>()).Mileage);

        await session.InsertAsync(NewCustomer("K-EVT"));
        await session.PublishAsync(new VehicleRetired("X-1", "K-EVT", 10));
        Assert.NotNull((await session.FindAsync<Customer>(c => c.No == "K-EVT"))!.LastContactAt);
    }
}

/// <summary>
/// Per-row Visible/Editable, DelayedInsert on the card, actions with options and clearing the environment.
/// </summary>
public class TestingKitDynamicsTests(ThingsTestEnvironment env) : IClassFixture<ThingsTestEnvironment>
{
    private static readonly Type ThingCard = ThingsTestEnvironment.Assembly.GetType("ThingCard")!;

    private static TableEntity NewThing(string no, bool locked = false)
    {
        var thing = (TableEntity)Activator.CreateInstance(ThingsTestEnvironment.Assembly.GetType("Thing")!)!;
        thing.GetType().GetProperty("No")!.SetValue(thing, no);
        thing.GetType().GetProperty("Locked")!.SetValue(thing, locked);
        return thing;
    }

    // The dynamic extension's pages cannot be named in C#: they are opened through reflection with the generic type.
    private static Task<dynamic> OpenAsync(TestSession session, string page, Func<Type, Task<object>> open)
        => open(ThingsTestEnvironment.Assembly.GetType(page)!).ContinueWith(t => (dynamic)t.Result);

    [Fact]
    public async Task Editable_and_visible_follow_the_stored_row()
    {
        await using var session = env.Admin;
        var locked = await Insert(session, NewThing("T-LOCK", locked: true));
        dynamic card = await OpenCard(session, "ThingCard", locked.SystemId);
        Assert.False(((TestField)card.Field("Name")).IsEditable);
        Assert.True(((TestField)card.Field("Secret")).IsVisible);
        DotFoundryTestException error = await Assert.ThrowsAsync<DotFoundryTestException>(() => (Task)card.SetAsync("Name", "x"));
        Assert.Equal(DotFoundryTestErrors.FieldNotEditable, error.Code);

        var open = await Insert(session, NewThing("T-OPEN"));
        card = await OpenCard(session, "ThingCard", open.SystemId);
        Assert.True(((TestField)card.Field("Name")).IsEditable);
        Assert.False(((TestField)card.Field("Secret")).IsVisible);
        error = await Assert.ThrowsAsync<DotFoundryTestException>(() => (Task)card.SetAsync("Secret", 1));
        Assert.Equal(DotFoundryTestErrors.FieldNotOnPage, error.Code);
    }

    [Fact]
    public async Task InvokeFailingAsync_returns_every_collected_error_and_fails_if_the_action_succeeds()
    {
        await using var session = env.Admin;
        var thing = await Insert(session, NewThing("T-FAIL"));
        dynamic card = await OpenCard(session, "ThingCard", thing.SystemId);
        IReadOnlyList<UserError> errors = await card.InvokeFailingAsync("CheckAll", null, null, CancellationToken.None);
        Assert.Equal(["Name must have a value.", "Locked must have a value."], errors.Select(e => e.Message));
        Assert.Equal(["Name", "Locked"], errors.Select(e => e.Field));
        Assert.All(errors, e => Assert.Equal(thing.SystemId, e.Record!.SystemId));
        // Nothing was saved: the action is rolled back with its errors.
        async Task<object?> ReasonAsync()
        {
            var row = Assert.Single(await Rows(session, "No=T-FAIL"));
            return row.GetType().GetProperty("Reason")!.GetValue(row);
        }
        Assert.Equal("", await ReasonAsync());

        await (Task)card.SetAsync("Name", "Named");
        await (Task)card.SetAsync("Locked", true);
        DotFoundryTestException error = await Assert.ThrowsAsync<DotFoundryTestException>(() => (Task)card.InvokeFailingAsync("CheckAll", null, null, CancellationToken.None));
        Assert.Equal(DotFoundryTestErrors.ActionDidNotFail, error.Code);
        Assert.Equal("Checked", await ReasonAsync());
    }

    [Fact]
    public async Task Delayed_insert_waits_until_the_card_is_closed()
    {
        await using var session = env.Admin;
        dynamic card = await OpenNew(session, "ThingDelayedCard");
        await (Task)card.SetAsync("No", "T-DELAY");
        await (Task)card.SetAsync("Name", "Later");
        Assert.True((bool)card.IsNew);
        await (Task)card.CloseAsync();
        Assert.False((bool)card.IsNew);
        Assert.Single(await Rows(session, "No=T-DELAY"));
    }

    [Fact]
    public async Task An_action_on_a_new_delayed_card_waits_for_the_key_and_inserts_the_row_first()
    {
        await using var session = env.Admin;
        dynamic card = await OpenNew(session, "ThingDelayedCard");
        Assert.False(((TestAction)await card.ActionAsync("Stamp", CancellationToken.None)).IsEnabled);
        await (Task)card.SetAsync("No", "T-ACT");
        await (Task)card.SetAsync("Name", "Early");
        Assert.True((bool)card.IsNew);
        Assert.True(((TestAction)await card.ActionAsync("Stamp", CancellationToken.None)).IsEnabled);

        await (Task)card.InvokeAsync("Stamp", null, null, CancellationToken.None);
        Assert.False((bool)card.IsNew);
        var row = Assert.Single(await Rows(session, "No=T-ACT"));
        Assert.Equal("Stamped Early", row.GetType().GetProperty("Reason")!.GetValue(row));
    }

    [Fact]
    public async Task The_dialog_of_New_asks_for_its_fields_and_the_key_and_inserts_only_on_Create()
    {
        await using var session = env.Admin;
        dynamic page = await OpenNew(session, "ThingDialogCard");
        var card = NewDialog(session, (PageMetadata)page.Metadata);
        await card.NewAsync(null);
        Assert.Equal(["No", "Name"], Asked(card));

        Assert.False(await card.CreateAsync());
        Assert.NotNull(card.Error);

        await Fill(card, "No", "T-DLG");
        await Fill(card, "Name", "Dialog");
        Assert.True(card.IsNew);
        Assert.Empty(await Rows(session, "No=T-DLG"));

        Assert.True(await card.CreateAsync());
        Assert.False(card.IsNew);
        Assert.Single(await Rows(session, "No=T-DLG"));
    }

    [Fact]
    public async Task The_dialog_of_New_shows_what_the_record_was_opened_with()
    {
        await using var session = env.Admin;
        dynamic page = await OpenNew(session, "ThingDialogCard");
        var card = NewDialog(session, (PageMetadata)page.Metadata);
        await card.NewAsync([new ListFilter("Locked", ListOperator.Equals, true), new ListFilter("Reason", ListOperator.Equals, "Copied"), new ListFilter("Secret", ListOperator.GreaterThan, 1)]);
        Assert.Equal(["No", "Name", "Locked", "Reason"], Asked(card));
    }

    private static CardSession NewDialog(TestSession session, PageMetadata page)
        => new(page, session.Services.GetRequiredService<TableService>(), session.Services.GetRequiredService<PageRecordsRunner>(), session.Services.GetRequiredService<PageTriggerRunner>()) { DeferInsert = true };

    private static Task Fill(CardSession card, string property, object value)
    {
        card.Entity!.GetType().GetProperty(property)!.SetValue(card.Entity, value);
        return card.ValidatedAsync(card.Page.Table.Field(property), null);
    }

    private static string[] Asked(CardSession card) => [.. card.NewDialogGroups().SelectMany(g => g.Fields).Select(f => f.Property.Name)];

    [Fact]
    public async Task An_action_with_options_needs_them()
    {
        await using var session = env.Admin;
        await Insert(session, NewThing("T-OPT"));
        dynamic list = await OpenList(session, "ThingList", "No=T-OPT");
        list.SelectAll();
        DotFoundryTestException missing = await Assert.ThrowsAsync<DotFoundryTestException>(() => (Task)list.InvokeAsync("Reject"));
        Assert.Equal(DotFoundryTestErrors.ActionOptionsMissing, missing.Code);

        await (Task)list.InvokeAsync("Reject", (Action<TableEntity>)(o => o.GetType().GetProperty("Reason")!.SetValue(o, "Duplicated")), null, CancellationToken.None);
        Assert.Equal("Duplicated", Assert.Single(await Rows(session, "No=T-OPT")).GetType().GetProperty("Reason")!.GetValue(Assert.Single(await Rows(session, "No=T-OPT"))));
    }

    [Fact]
    public async Task Reset_empties_the_tables_of_the_extension_under_test()
    {
        await using var session = env.Admin;
        await Insert(session, NewThing("T-RESET"));
        await env.ResetAsync();
        Assert.Empty(await Rows(session, "No=T-RESET"));
    }

    private static async Task<TableEntity> Insert(TestSession session, TableEntity thing)
        => (TableEntity)(await session.Tables().SaveAsync(session.Environment.Model.FindTable(thing.GetType())!, thing, null)).Entity;

    private static async Task<IReadOnlyList<TableEntity>> Rows(TestSession session, params string[] filters)
    {
        dynamic list = await OpenList(session, "ThingList", filters);
        return (IReadOnlyList<TableEntity>)list.Rows;
    }

    private static Task<object> OpenCard(TestSession session, string page, Guid id) => Invoke(session, nameof(TestSession.OpenCardAsync), page, [id, CancellationToken.None], typeof(Guid));
    private static Task<object> OpenNew(TestSession session, string page) => Invoke(session, nameof(TestSession.OpenNewAsync), page, [null, CancellationToken.None]);
    private static Task<object> OpenList(TestSession session, string page, params string[] filters) => Invoke(session, nameof(TestSession.OpenListAsync), page, [filters]);

    private static async Task<object> Invoke(TestSession session, string method, string page, object?[] arguments, Type? first = null)
    {
        var candidates = typeof(TestSession).GetMethods().Where(m => m.Name == method && m.IsGenericMethodDefinition && m.GetParameters().Length == arguments.Length);
        var definition = first is null ? candidates.Single() : candidates.Single(m => m.GetParameters()[0].ParameterType == first);
        var task = (Task)definition.MakeGenericMethod(ThingsTestEnvironment.Assembly.GetType(page)!).Invoke(session, arguments)!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }
}

file static class SessionServices
{
    public static DotFoundry.Runtime.TableService Tables(this TestSession session)
        => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<DotFoundry.Runtime.TableService>(session.Services);
}

/// <summary>What the kit checks without a database: dependencies, model, package and missing PostgreSQL.</summary>
public class TestingKitOfflineTests
{
    private sealed class OnlyFabrikam : DotFoundryTestEnvironment
    {
        protected override void Configure(DotFoundryTestOptions options) => options.AddExtension<Vehicle>().UseConnectionString("");
    }

    private sealed class Broken : DotFoundryTestEnvironment
    {
        protected override void Configure(DotFoundryTestOptions options) => options.UseConnectionString("").AddExtension(DynamicAssembly.Compile("kit.broken", """
            [Table("thing")] public class Thing : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; }
            [Page] public class ThingList : ListPage<Thing>
            {
                protected override void Build(ListBuilder<Thing> list) => list.Column(t => t.No);
                [PageAction("Bad")] public void Bad(int howMany) { }
            }
            """, "Kit.Broken"));
    }

    private sealed class NoDatabase : DotFoundryTestEnvironment
    {
        protected override void Configure(DotFoundryTestOptions options) => options.AddExtension<Customer>().UseConnectionString("");
    }

    [Fact]
    public async Task A_missing_dependency_is_DF0302()
        => Assert.Equal(DotFoundryTestErrors.DependencyMissing, (await Assert.ThrowsAsync<DotFoundryTestException>(() => new OnlyFabrikam().InitializeAsync().AsTask())).Code);

    [Fact]
    public async Task A_model_with_errors_is_DF0301_with_the_report()
    {
        var error = await Assert.ThrowsAsync<DotFoundryTestException>(() => new Broken().InitializeAsync().AsTask());
        Assert.Equal(DotFoundryTestErrors.ExtensionInvalid, error.Code);
        Assert.Contains("DF0011", error.Message);
    }

    [Fact]
    public async Task Without_PostgreSQL_the_session_skips_with_DF0300()
    {
        await using var env = new NoDatabase();
        await env.InitializeAsync();
        Assert.False(env.IsAvailable);
        var skip = Assert.ThrowsAny<Exception>(() => env.Session());
        Assert.Contains(DotFoundryTestErrors.DatabaseUnavailable, skip.Message);
    }

    [Fact]
    public void Model_and_package_checks()
    {
        var model = DotFoundryAssert.CompilesWithoutErrors(typeof(Vehicle).Assembly, typeof(Customer).Assembly);
        Assert.NotNull(model.FindTable(typeof(Vehicle)));
        Assert.Equal("fabrikam.vehicles", DotFoundryAssert.PackageIsValid(TestPackages.Vehicles()).ExtensionId);
        var invalid = Assert.Throws<DotFoundryTestException>(() => DotFoundryAssert.PackageIsValid([1, 2, 3]));
        Assert.Equal(DotFoundryTestErrors.ExtensionInvalid, invalid.Code);
    }
}
