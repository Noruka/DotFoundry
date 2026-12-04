using Acme.Customers;
using Fabrikam.Vehicles;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Tables;
using DotFoundry.Testing;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Acme y Fabrikam (que la extiende) instalados como en el host, con un servicio de Fabrikam sustituido por la prueba.</summary>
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

/// <summary>Una extensión compilada en la prueba con lo que las muestras no tienen: Visible/Editable por fila, DelayedInsert en la ficha y una acción con opciones.</summary>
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
        }

        [Page(DelayedInsert = true)] public class ThingDelayedCard : CardPage<Thing>
        {
            protected override void Build(CardBuilder<Thing> card) => card.Group("General", g => { g.Field(t => t.No); g.Field(t => t.Name); });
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

/// <summary>El kit de pruebas para extensiones (DotFoundry.Testing) sobre Acme y Fabrikam: entorno, sesiones, páginas, acciones, permisos y jobs.</summary>
public class TestingKitTests(FleetTestEnvironment env) : IClassFixture<FleetTestEnvironment>
{
    private static Customer NewCustomer(string no, string name = "Contoso", bool blocked = false) => new() { No = no, Name = name, Blocked = blocked };

    [Fact]
    public async Task The_environment_installs_the_extensions_with_their_lifecycle_and_permission_sets()
    {
        await using var admin = env.Admin;
        // La instalación por empresa de Fabrikam siembra un vehículo en cada empresa.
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
        Assert.Equal("Contoso", (await session.FindAsync<Customer>(c => c.No == "K-CARD"))!.Name);   // aún sin escribir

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

        // OnAfterValidate de Fabrikam: más del 20 % necesita un responsable de flota.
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
        // Insertada, cambiar la clave la renombra al escribir (03/12/2026).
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

        // La navegación que pidió la acción se abre como otra página de prueba.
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

        // Una acción de selección sin filas seleccionadas está deshabilitada.
        Assert.Equal(DotFoundryTestErrors.ActionUnavailable, (await Assert.ThrowsAsync<DotFoundryTestException>(() => list.InvokeAsync(nameof(CustomerList.Unblock)))).Code);

        await list.Select<Customer>(c => c.No == "K-L1").InvokeAsync(nameof(CustomerList.Unblock));
        Assert.Equal(["K-L2"], list.RowsAs<Customer>().Select(c => c.No));   // la lista se relee con sus filtros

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

        // FLEET lee clientes pero no los modifica: Block exige Modify y la ficha no deja escribir.
        var list = await ana.OpenListAsync<CustomerList>("No=K-PERM");
        var denied = await Assert.ThrowsAsync<DotFoundryTestException>(() => list.Select<Customer>(_ => true).InvokeAsync(nameof(CustomerList.Block)));
        Assert.Equal(DotFoundryTestErrors.ActionDenied, denied.Code);
        var card = await ana.OpenCardAsync<CustomerCard>(list.Rows.Single());
        Assert.Equal(DotFoundryTestErrors.ActionDenied, (await Assert.ThrowsAsync<DotFoundryTestException>(() => card.SetAsync((Customer c) => c.Name, "No"))).Code);
        await Assert.ThrowsAsync<DotFoundry.Security.PermissionDeniedException>(() => ana.InsertAsync(NewCustomer("K-PERM2")));

        // Sus vehículos sí, y el servicio de Fabrikam que la prueba sustituyó llega a la acción.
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

/// <summary>Visible/Editable por fila, DelayedInsert en la ficha, acciones con opciones y vaciar el entorno.</summary>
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

    // Las páginas de la extensión dinámica no se pueden nombrar en C#: se abren por reflexión con el tipo genérico.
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

/// <summary>Lo que el kit comprueba sin base de datos: dependencias, modelo, paquete y la falta de PostgreSQL.</summary>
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
    public async Task A_missing_dependency_is_WK0302()
        => Assert.Equal(DotFoundryTestErrors.DependencyMissing, (await Assert.ThrowsAsync<DotFoundryTestException>(() => new OnlyFabrikam().InitializeAsync().AsTask())).Code);

    [Fact]
    public async Task A_model_with_errors_is_WK0301_with_the_report()
    {
        var error = await Assert.ThrowsAsync<DotFoundryTestException>(() => new Broken().InitializeAsync().AsTask());
        Assert.Equal(DotFoundryTestErrors.ExtensionInvalid, error.Code);
        Assert.Contains("DF0011", error.Message);
    }

    [Fact]
    public async Task Without_PostgreSQL_the_session_skips_with_WK0300()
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
