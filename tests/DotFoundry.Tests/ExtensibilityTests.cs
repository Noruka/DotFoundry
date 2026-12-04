using Acme.Customers;
using Fabrikam.Vehicles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Events;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Security;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// The compiler on extensibility: table and page extensions, subscribers, lifecycle, jobs and permission sets.
/// </summary>
public class ExtensibilityCompilerTests
{
    private static readonly MetadataModel Model = MetadataCompiler.Compile(typeof(Customer).Assembly, typeof(Vehicle).Assembly);

    [Fact]
    public void A_table_extension_is_a_companion_table_whose_fields_join_the_base_table()
    {
        var customer = Model.FindTable(typeof(Customer))!;
        var fleet = Model.FindTable(typeof(CustomerFleet))!;
        Assert.True(fleet.IsExtension);
        Assert.Same(customer, fleet.Extends);
        Assert.Equal("fabrikam_vehicles", fleet.Schema);
        Assert.Equal("customer", fleet.Name);
        Assert.Contains(fleet, customer.Extensions);

        var discount = customer.FindField("CustomerFleet.FleetDiscount")!;
        Assert.True(discount.IsExtensionField);
        Assert.Same(fleet, discount.Owner);
        Assert.Equal("CustomerFleet.FleetDiscount", discount.Key);
        Assert.Same(discount, customer.Field(typeof(CustomerFleet).GetProperty(nameof(CustomerFleet.FleetDiscount))!));
        Assert.Contains(customer.AllFields, f => f.Key == "CustomerFleet.FleetManager");
        Assert.DoesNotContain(customer.Fields, f => f.IsExtensionField);
        Assert.Equal("No", customer.Field("No").Key);

        var entity = new Customer { No = "C1" };
        discount.SetValue(entity, 12.5m);
        Assert.Equal(12.5m, entity.Extension<CustomerFleet>().FleetDiscount);
        Assert.Equal(12.5m, discount.GetValue(entity));
    }

    [Fact]
    public void A_page_extension_places_fields_columns_groups_and_filter_fields_on_another_extensions_page()
    {
        var card = Model.FindPage(typeof(CustomerCard).FullName!)!;
        var general = card.Layout.Groups.Single(g => g.Caption == "General");
        var names = general.Fields.Select(f => f.Property.Name).ToList();
        Assert.Equal(names.IndexOf(nameof(Customer.Email)) + 1, names.IndexOf(nameof(CustomerFleet.FleetManager)));
        var fleet = card.Layout.Groups.Last();
        Assert.Equal("Fleet", fleet.Caption);
        Assert.Equal([nameof(CustomerFleet.FleetDiscount), nameof(CustomerFleet.PreferredFuel)], fleet.Fields.Select(f => f.Property.Name));
        Assert.Equal("N2", fleet.Fields[0].Format);
        Assert.NotNull(card.FindAction("OpenVehicles"));

        var list = Model.FindPage(typeof(CustomerList).FullName!)!;
        var columns = list.Layout.Columns.Select(c => c.Property.Name).ToList();
        Assert.Equal(columns.IndexOf(nameof(Customer.CreditLimit)) + 1, columns.IndexOf(nameof(CustomerFleet.FleetDiscount)));
        Assert.Contains(list.Layout.FilterFields, f => f.Property.Name == nameof(CustomerFleet.FleetManager));
    }

    [Fact]
    public void Subscribers_lifecycles_jobs_permission_sets_and_startups_are_compiled()
    {
        var customer = Model.FindTable(typeof(Customer))!;
        Assert.Single(Model.SubscribersOf(typeof(Customer), TableEvent.OnBeforeDelete));
        Assert.Single(Model.SubscribersOf(typeof(Customer), TableEvent.OnBeforeModify));
        var validate = Assert.Single(Model.SubscribersOf(typeof(Customer), TableEvent.OnAfterValidate));
        Assert.Equal(nameof(CustomerFleet.FleetDiscount), validate.Field);
        Assert.Empty(Model.SubscribersOf(typeof(Vehicle), TableEvent.OnBeforeDelete));
        var integration = Assert.Single(Model.SubscribersOf(typeof(VehicleRetired)));
        Assert.Equal([SubscriberParameter.Event, SubscriberParameter.Data], integration.Parameters);

        var lifecycle = Assert.Single(Model.Lifecycles);
        Assert.Equal(typeof(FabrikamLifecycle), lifecycle.ClrType);
        Assert.Equal("fabrikam.vehicles", lifecycle.Extension.Id);

        var job = Assert.Single(Model.Jobs);
        Assert.Equal("fabrikam.vehicles:add-daily-mileage", job.Id);
        Assert.Equal("0 3 * * *", job.Cron);
        Assert.True(job.PerCompany);
        Assert.Same(job, Model.FindJob(typeof(AddDailyMileageJob)));

        var set = Assert.Single(Model.PermissionSets);
        Assert.Equal("FLEET", set.Code);
        Assert.Equal("Fleet management", set.Name);
        Assert.Equal(TablePermission.All, set.Tables.Single(t => t.Table.ClrType == typeof(Vehicle)).Permission);
        Assert.Equal(TablePermission.All, set.Tables.Single(t => t.Table.ClrType == typeof(CustomerFleet)).Permission);
        Assert.Equal(TablePermission.Read, set.Tables.Single(t => t.Table == customer).Permission);
        Assert.Contains(set.Pages, p => p.ClrType == typeof(VehicleList));
        Assert.Contains(set.Pages, p => p.ClrType == typeof(CustomerCard));

        Assert.Equal(typeof(FabrikamStartup), Assert.Single(Model.Startups).ClrType);

        // An action that receives services: the parameter is marked to be resolved at run time.
        var action = Model.FindPage(typeof(VehicleList).FullName!)!.FindAction("AverageMileage")!;
        Assert.Contains(ActionParameter.Service, action.Parameters);
        Assert.Contains(typeof(IMileageService), action.ParameterTypes);
    }

    [Fact]
    public void Invalid_table_extensions_are_DF0050()
    {
        var noAttribute = DynamicAssembly.Compile("x.one", """
            [Table("item")] public class Item : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; }
            public class ItemExtra : TableExtension<Item> { [Field("color")] public string? Color { get; set; } }
            """);
        Assert.Equal(MetadataErrorCodes.InvalidTableExtension, Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(noAttribute)).Errors.Single().Code);

        var wrongBase = DynamicAssembly.Compile("x.two", """
            [Table("item")] public class Item : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; }
            [Table("other")] public class Other : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; }
            [ExtendsTable(typeof(Other))] public class ItemExtra : TableExtension<Item> { [Field("color")] public string? Color { get; set; } }
            """);
        Assert.Equal(MetadataErrorCodes.InvalidTableExtension, Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(wrongBase)).Errors.Single().Code);

        var notATable = DynamicAssembly.Compile("x.three", """
            public class Plain { }
            [ExtendsTable(typeof(Plain))] public class PlainExtra : TableExtension { [Field("color")] public string? Color { get; set; } }
            """);
        Assert.Equal(MetadataErrorCodes.InvalidTableExtension, Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(notATable)).Errors.Single().Code);
    }

    [Fact]
    public void Invalid_page_extensions_are_DF0051()
    {
        var unknownField = DynamicAssembly.Compile("x.four", """
            [Table("item")] public class Item : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; }
            [Table("other")] public class Other : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; [Field("name")] public string? Name { get; set; } }
            [Page] public class ItemList : ListPage<Item> { protected override void Build(ListBuilder<Item> list) => list.Column(i => i.No); }
            [ExtendsPage(typeof(ItemList))] public class ItemListMore : PageExtension<Item>
            {
                protected override void Build(PageExtensionBuilder<Item> page) => page.AddColumn<Other>(o => o.Name);
            }
            """);
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(unknownField)).Errors.Single();
        Assert.Equal(MetadataErrorCodes.InvalidPageExtension, error.Code);
        Assert.Contains("not a field of Item", error.Message);

        var wrongEntity = DynamicAssembly.Compile("x.five", """
            [Table("item")] public class Item : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; }
            [Table("other")] public class Other : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; }
            [Page] public class ItemList : ListPage<Item> { protected override void Build(ListBuilder<Item> list) => list.Column(i => i.No); }
            [ExtendsPage(typeof(ItemList))] public class ItemListMore : PageExtension<Other>
            {
                protected override void Build(PageExtensionBuilder<Other> page) => page.AddColumn<Other>(o => o.No);
            }
            """);
        Assert.Equal(MetadataErrorCodes.InvalidPageExtension, Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(wrongEntity)).Errors.Single().Code);

        var missingAnchor = DynamicAssembly.Compile("x.six", """
            [Table("item")] public class Item : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; [Field("name")] public string? Name { get; set; } [Field("size")] public int Size { get; set; } }
            [Page] public class ItemList : ListPage<Item> { protected override void Build(ListBuilder<Item> list) => list.Column(i => i.No); }
            [ExtendsPage(typeof(ItemList))] public class ItemListMore : PageExtension<Item>
            {
                protected override void Build(PageExtensionBuilder<Item> page) => page.AddColumn<Item>(i => i.Size).After<Item>(i => i.Name);
            }
            """);
        Assert.Equal(MetadataErrorCodes.InvalidPageExtension, Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(missingAnchor)).Errors.Single().Code);
    }

    [Fact]
    public void Invalid_subscribers_lifecycles_jobs_and_permission_sets_are_DF0052_to_DF0055()
    {
        var subscriber = DynamicAssembly.Compile("x.seven", """
            [Table("item")] public class Item : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; }
            public class Handlers
            {
                [DotFoundry.Events.EventSubscriber(typeof(Item), DotFoundry.Events.TableEvent.OnBeforeInsert)] public int Wrong(Item item) => 0;
                [DotFoundry.Events.EventSubscriber(typeof(string), DotFoundry.Events.TableEvent.OnBeforeInsert)] public void NotATable(string s) { }
                [DotFoundry.Events.EventSubscriber(typeof(Item), DotFoundry.Events.TableEvent.OnBeforeInsert, Field = "No")] public void FieldOnInsert(Item item) { }
            }
            """);
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(subscriber)).Errors;
        Assert.Equal(3, errors.Count);
        Assert.All(errors, e => Assert.Equal(MetadataErrorCodes.InvalidEventSubscriber, e.Code));

        var lifecycles = DynamicAssembly.Compile("x.eight", """
            public class One : ExtensionLifecycle { }
            public class Two : ExtensionLifecycle { }
            """);
        Assert.Equal(MetadataErrorCodes.InvalidLifecycle, Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(lifecycles)).Errors.Single().Code);

        var jobs = DynamicAssembly.Compile("x.nine", """
            public class NoName : DotFoundry.Jobs.IJob { public System.Threading.Tasks.Task RunAsync(DotFoundry.Jobs.JobContext context) => System.Threading.Tasks.Task.CompletedTask; }
            [DotFoundry.Jobs.Job("bad cron", Cron = "every day")] public class BadCron : DotFoundry.Jobs.IJob { public System.Threading.Tasks.Task RunAsync(DotFoundry.Jobs.JobContext context) => System.Threading.Tasks.Task.CompletedTask; }
            """);
        var jobErrors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(jobs)).Errors;
        Assert.NotEmpty(jobErrors);
        Assert.All(jobErrors, e => Assert.Equal(MetadataErrorCodes.InvalidJob, e.Code));

        var permissions = DynamicAssembly.Compile("x.ten", """
            public class NotATable { }
            [DotFoundry.Security.PermissionSet("X", "X")] public class Bad : DotFoundry.Security.PermissionSetDefinition { protected override void Build(DotFoundry.Security.PermissionSetBuilder p) => p.Table(typeof(NotATable), DotFoundry.Security.TablePermission.Read); }
            """);
        Assert.Equal(MetadataErrorCodes.InvalidPermissionSet, Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(permissions)).Errors.Single().Code);
    }
}

/// <summary>
/// Extensibility with PostgreSQL and both sample extensions loaded in an environment: companion table, events between
/// extensions, per-company installation, upgrade with tags, jobs and actions with services.
/// </summary>
public class ExtensibilityRuntimeTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 10, 10, 20, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task Extensions_install_per_company_extend_tables_and_pages_and_react_to_events()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, Clock, typeof(Customer).Assembly, typeof(Vehicle).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Environments.Single(e => e.Name == "production");
        var model = production.Models.Current;
        var customers = model.FindTable(typeof(Customer))!;
        var vehicles = model.FindTable(typeof(Vehicle))!;

        // Installation: the per-company step seeded the demo vehicle in Main and recorded what was installed.
        await using (var session = PlatformServices.Session(provider, production, "Main"))
        {
            var tables = session.ServiceProvider.GetRequiredService<TableService>();
            var seeded = await tables.ListAsync(vehicles, new ListQuery());
            Assert.Equal(["DEMO-001"], seeded.Items.Cast<Vehicle>().Select(v => v.Plate));
            await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
            var installed = await context.Set<InstalledExtension>().AsNoTracking().Where(i => i.ExtensionId != "dotfoundry.platform").OrderBy(i => i.ExtensionId).ToListAsync();
            Assert.Equal(["acme.customers", "fabrikam.vehicles"], installed.Select(i => i.ExtensionId));
            Assert.All(installed, i => Assert.Contains("Main", i.InstalledCompanies.Split('|')));
            Assert.Equal(Clock.GetUtcNow(), installed[1].InstalledAt);
        }

        // A new company gets its own per-company installation.
        await using (var session = PlatformServices.Session(provider, production, company: null))
        {
            await session.ServiceProvider.GetRequiredService<CompanyService>().CreateAsync("Branch", "Branch Office");
        }
        await using (var session = PlatformServices.Session(provider, production, "Branch"))
        {
            var seeded = await session.ServiceProvider.GetRequiredService<TableService>().ListAsync(vehicles, new ListQuery());
            Assert.Equal(["DEMO-001"], seeded.Items.Cast<Vehicle>().Select(v => v.Plate));
        }

        await using (var session = PlatformServices.Session(provider, production, "Main"))
        {
            var tables = session.ServiceProvider.GetRequiredService<TableService>();

            // Companion table: the extension's fields are saved with the base row and come back with it.
            var acme = new Customer { No = "C001", Name = "Acme Fleet", Kind = CustomerKind.Company };
            acme.Extension<CustomerFleet>().FleetDiscount = 15;
            acme.Extension<CustomerFleet>().FleetManager = "Ana";
            await tables.SaveAsync(customers, acme, null);
            await tables.SaveAsync(customers, new Customer { No = "C002", Name = "No fleet", Kind = CustomerKind.Company }, null);
            var third = new Customer { No = "C003", Name = "Small fleet", Kind = CustomerKind.Person };
            third.Extension<CustomerFleet>().FleetDiscount = 3;
            await tables.SaveAsync(customers, third, null);

            var found = await tables.FindAsync(customers, acme.SystemId);
            var fleet = Assert.IsType<Customer>(found!.Entity).Extension<CustomerFleet>();
            Assert.True(fleet.IsPersisted);
            Assert.Equal(15, fleet.FleetDiscount);
            Assert.Equal("Ana", fleet.FleetManager);
            Assert.Equal(acme.SystemId, fleet.SystemId);

            // A customer without a companion row reads default values and creates the row when modified.
            var plain = await tables.FindAsync(customers, (await tables.ListAsync(customers, new ListQuery { Filters = [new ListFilter("No", ListOperator.Equals, "C002")] })).Items[0].SystemId);
            Assert.False(((Customer)plain!.Entity).Extension<CustomerFleet>().IsPersisted);
            ((Customer)plain.Entity).Extension<CustomerFleet>().FleetDiscount = 7;
            await tables.SaveAsync(customers, plain.Entity, plain.Version);
            Assert.Equal(7, ((Customer)(await tables.FindAsync(customers, plain.Entity.SystemId))!.Entity).Extension<CustomerFleet>().FleetDiscount);

            // Filter and sort by an extension field, with its "Class.Property" key.
            var big = await tables.ListAsync(customers, new ListQuery { Filters = [new ListFilter("CustomerFleet.FleetDiscount", ListOperator.GreaterThan, 5)], Sort = [new ListSort("CustomerFleet.FleetDiscount", Descending: true)] });
            Assert.Equal(["C001", "C002"], big.Items.Cast<Customer>().Select(c => c.No));
            Assert.Equal(2, big.Total);
            var sorted = await tables.ListAsync(customers, new ListQuery { Sort = [new ListSort("CustomerFleet.FleetDiscount")] });
            Assert.Equal(["C003", "C002", "C001"], sorted.Items.Cast<Customer>().Select(c => c.No));

            // The extension's OnValidate hook and the card's OnAfterValidate subscriber.
            var editing = (Customer)(await tables.FindAsync(customers, acme.SystemId))!.Entity;
            var discount = customers.Field("CustomerFleet.FleetDiscount");
            Assert.Throws<FieldValidationException>(() => EntityTools.Validate(editing, discount, 80m));
            var events = session.ServiceProvider.GetRequiredService<EventDispatcher>();
            await events.ValidateAsync(editing, discount, 30m);          // has a fleet manager: passes
            editing.Extension<CustomerFleet>().FleetManager = null;
            await Assert.ThrowsAsync<FieldValidationException>(() => events.ValidateAsync(editing, discount, 30m));

            // Table events across extensions: Fabrikam blocks deleting a customer with vehicles and releases a blocked
            // customer's vehicles.
            var van = new Vehicle { Plate = "FLEET-1", Model = "Van", CustomerNo = "C001", InServiceSince = new DateOnly(2026, 2, 1), Mileage = 500 };
            await tables.SaveAsync(vehicles, van, null);
            var blocked = await Assert.ThrowsAsync<PlatformException>(() => tables.DeleteAsync(customers, [acme.SystemId]));
            Assert.Contains("still has vehicles", blocked.Message);
            Assert.NotNull(await tables.FindAsync(customers, acme.SystemId));

            var toBlock = await tables.FindAsync(customers, acme.SystemId);
            ((Customer)toBlock!.Entity).Blocked = true;
            await tables.SaveAsync(customers, toBlock.Entity, toBlock.Version);
            Assert.Null(((Vehicle)(await tables.FindAsync(vehicles, van.SystemId))!.Entity).CustomerNo);

            // Now it is deleted, and the companion row goes with the base row (cascading foreign key).
            Assert.Equal(1, await tables.DeleteAsync(customers, [acme.SystemId]));
            await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
            Assert.Equal(0, await context.Set<CustomerFleet>().CountAsync(f => f.SystemId == acme.SystemId));
            Assert.Equal(1, await context.Set<CustomerFleet>().CountAsync(f => f.FleetDiscount == 7));
        }
    }

    [Fact]
    public async Task Actions_receive_extension_services_publish_integration_events_and_jobs_run_per_company()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, Clock, typeof(Customer).Assembly, typeof(Vehicle).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Environments.Single(e => e.Name == "production");
        var model = production.Models.Current;
        var customers = model.FindTable(typeof(Customer))!;
        var vehicles = model.FindTable(typeof(Vehicle))!;
        var vehicleList = model.FindPage(typeof(VehicleList).FullName!)!;

        // Own company (the tests in the class share the database); the per-company installation seeds DEMO-001.
        await using (var admin = PlatformServices.Session(provider, production, company: null))
            await admin.ServiceProvider.GetRequiredService<CompanyService>().CreateAsync("Fleet", "Fleet Co.");
        await using var session = PlatformServices.Session(provider, production, "Fleet");
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var runner = session.ServiceProvider.GetRequiredService<PageActionRunner>();
        await tables.SaveAsync(customers, new Customer { No = "C010", Name = "Owner" }, null);
        var car = new Vehicle { Plate = "CAR-1", Model = "Car", CustomerNo = "C010", InServiceSince = new DateOnly(2026, 3, 1), Mileage = 1800 };
        await tables.SaveAsync(vehicles, car, null);
        var parked = new Vehicle { Plate = "CAR-2", Model = "Parked", Mileage = 0 };   // no InServiceSince: the job leaves it alone
        await tables.SaveAsync(vehicles, parked, null);

        // A service registered by IExtensionStartup reaches the action through injection.
        var outcome = await runner.RunAsync(vehicleList, vehicleList.FindAction("AverageMileage")!, ActionTarget.None);
        Assert.Equal("Average mileage: 1,000 km.", Assert.Single(outcome.Messages));   // (1200 + 1800 + 0) / 3

        // An integration event published from the action and handled in the same transaction.
        await runner.RunAsync(vehicleList, vehicleList.FindAction("Retire")!, ActionTarget.Rows(vehicles, [car.SystemId]));
        Assert.Null(await tables.FindAsync(vehicles, car.SystemId));
        var owner = (Customer)(await tables.ListAsync(customers, new ListQuery { Filters = [new ListFilter("No", ListOperator.Equals, "C010")] })).Items[0];
        Assert.NotNull(owner.LastContactAt);

        // The job declared with [Job], run as Hangfire would for a company and with a parameter.
        var jobs = session.ServiceProvider.GetRequiredService<ExtensionJobRunner>();
        await jobs.RunAsync(production.Name, "fabrikam.vehicles:add-daily-mileage", "Fleet", new Dictionary<string, string> { ["km"] = "50" }, CancellationToken.None);
        var after = (await tables.ListAsync(vehicles, new ListQuery { Sort = [new ListSort("Plate")] })).Items.Cast<Vehicle>().ToList();
        Assert.Equal([("CAR-2", 0m), ("DEMO-001", 1250m)], after.Select(v => (v.Plate, v.Mileage)));
        // Installation seeded a recurring job queue entry per company; "Run Once Now" and the dispatcher run it.
        var factory = session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        await using (var unit = await UnitOfWorkScope.BeginAsync(factory))
        {
            var entry = await unit.Context.Set<Runtime.JobQueue.JobQueueEntry>().SingleAsync(e => e.Job == "fabrikam.vehicles:add-daily-mileage" && e.Company == "Fleet" && e.Seeded);
            await new Runtime.JobQueue.JobQueueService(unit.Context, session.ServiceProvider).RunNowAsync(entry.Id);
            await unit.CompleteAsync();
        }
        var ran = await provider.GetRequiredService<Runtime.JobQueue.JobQueueDispatcher>().RunAsync(production, inline: true);
        await using (var check = await factory.CreateDbContextAsync())
        {
            var state = await check.Set<Runtime.JobQueue.JobQueueEntry>().AsNoTracking().SingleAsync(e => e.Job == "fabrikam.vehicles:add-daily-mileage" && e.Company == "Fleet" && e.Seeded);
            Assert.Equal(state.Id, Assert.Single(ran));
            Assert.Equal(Runtime.JobQueue.JobQueueStatus.Ready, state.Status);   // recurring: back in the queue for tomorrow
            var log = await check.Set<Runtime.JobQueue.JobQueueLogEntry>().AsNoTracking().SingleAsync(l => l.EntryId == state.Id);
            Assert.Equal(Runtime.JobQueue.JobQueueLogStatus.Success, log.Status);
        }
        Assert.Equal(1350m, ((Vehicle)(await tables.ListAsync(vehicles, new ListQuery { Filters = [new ListFilter("Plate", ListOperator.Equals, "DEMO-001")] })).Items[0]).Mileage);
    }

    [Fact]
    public async Task Upgrades_run_once_per_version_with_tags_that_survive_retries()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, Clock, typeof(Customer).Assembly, typeof(Vehicle).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Environments.Single(e => e.Name == "production");
        var customers = production.Models.Current.FindTable(typeof(Customer))!;

        await using (var admin = PlatformServices.Session(provider, production, company: null))
            await admin.ServiceProvider.GetRequiredService<CompanyService>().CreateAsync("Upgrade", "Upgrade Co.");
        await using var session = PlatformServices.Session(provider, production, "Upgrade");
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        await tables.SaveAsync(customers, new Customer { No = "U001", Name = "Company", Kind = CustomerKind.Company }, null);
        await tables.SaveAsync(customers, new Customer { No = "U002", Name = "Person", Kind = CustomerKind.Person }, null);
        var factory = session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();

        // Simulate an older installed version: reconciling runs OnUpgradePerCompany once.
        await UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var row = await context.Set<InstalledExtension>().FirstAsync(i => i.ExtensionId == "fabrikam.vehicles");
            row.Version = "0.9.0";
        });
        var lifecycles = provider.GetRequiredService<ExtensionLifecycleRunner>();
        await lifecycles.ReconcileAsync(production);

        var company = (Customer)(await tables.ListAsync(customers, new ListQuery { Filters = [new ListFilter("No", ListOperator.Equals, "U001")] })).Items[0];
        var person = (Customer)(await tables.ListAsync(customers, new ListQuery { Filters = [new ListFilter("No", ListOperator.Equals, "U002")] })).Items[0];
        Assert.Equal(5, company.Extension<CustomerFleet>().FleetDiscount);
        Assert.Equal(0, person.Extension<CustomerFleet>().FleetDiscount);
        await using (var context = await factory.CreateDbContextAsync())
        {
            var installed = await context.Set<InstalledExtension>().AsNoTracking().FirstAsync(i => i.ExtensionId == "fabrikam.vehicles");
            Assert.Equal(new Version(1, 0, 0, 0), Version.Parse(installed.Version));
            Assert.Equal(Clock.GetUtcNow(), installed.UpgradedAt);
            var tag = Assert.Single(await context.Set<UpgradeTag>().AsNoTracking().Where(t => t.Company == "Upgrade").ToListAsync());
            Assert.Equal(("fabrikam.vehicles", "FLEET-DEFAULT-DISCOUNT-2026-10"), (tag.ExtensionId, tag.Tag));
        }

        // Reconciling again repeats nothing; even if the version went back, the tag prevents repeating the migration.
        var edited = await tables.FindAsync(customers, company.SystemId);
        ((Customer)edited!.Entity).Extension<CustomerFleet>().FleetDiscount = 0;
        await tables.SaveAsync(customers, edited.Entity, edited.Version);
        await lifecycles.ReconcileAsync(production);
        await UnitOfWorkScope.RunAsync(factory, async context => (await context.Set<InstalledExtension>().FirstAsync(i => i.ExtensionId == "fabrikam.vehicles")).Version = "0.9.0");
        await lifecycles.ReconcileAsync(production);
        Assert.Equal(0, ((Customer)(await tables.FindAsync(customers, company.SystemId))!.Entity).Extension<CustomerFleet>().FleetDiscount);
        await using (var context = await factory.CreateDbContextAsync())
            Assert.Equal(1, await context.Set<UpgradeTag>().CountAsync(t => t.Company == "Upgrade"));
    }
}

/// <summary>Permission sets declared in code reach the security table as system permission sets.</summary>
public class PermissionSetSyncTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Declared_permission_sets_are_upserted_as_system_sets_and_manual_ones_are_left_alone()
    {
        pg.SkipIfUnavailable();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<DotFoundry.Security.Model.SecurityDbContext>(options => options.UseNpgsql(pg.ConnectionString, n => n.MigrationsHistoryTable("__migrations", DotFoundry.Security.SecurityDefaults.Schema)).UseOpenIddict<Guid>());
        services.AddSingleton<DotFoundry.Security.Services.PermissionCache>();
        services.AddSingleton<DotFoundry.Security.Services.PermissionSetSync>();
        await using var provider = services.BuildServiceProvider();
        using (var scope = provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<DotFoundry.Security.Model.SecurityDbContext>().Database.MigrateAsync();
        var model = MetadataCompiler.Compile(typeof(Customer).Assembly, typeof(Vehicle).Assembly);
        var sync = provider.GetRequiredService<DotFoundry.Security.Services.PermissionSetSync>();

        // A hand-made permission set with the code of a declared one is left alone.
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DotFoundry.Security.Model.SecurityDbContext>();
            db.PermissionSets.Add(new DotFoundry.Security.Model.PermissionSet { Id = Guid.CreateVersion7(), Code = "MANUAL", Name = "Hand made" });
            await db.SaveChangesAsync();
        }
        var manual = model.PermissionSets[0] with { Code = "MANUAL", Name = "From code" };

        await sync.SyncAsync([.. model.PermissionSets, manual]);
        await sync.SyncAsync(model.PermissionSets);     // no changes: nothing is rewritten

        using var check = provider.CreateScope();
        var sets = await check.ServiceProvider.GetRequiredService<DotFoundry.Security.Model.SecurityDbContext>().PermissionSets.Include(s => s.Entries).OrderBy(s => s.Code).ToListAsync();
        Assert.Equal(["FLEET", "MANUAL"], sets.Select(s => s.Code));
        var fleet = sets[0];
        Assert.True(fleet.IsSystem);
        Assert.Equal("Fleet management", fleet.Name);
        var vehicle = Assert.Single(fleet.Entries, e => e.ObjectName == "fabrikam_vehicles.vehicle");
        Assert.True(vehicle.Read && vehicle.Insert && vehicle.Modify && vehicle.Delete);
        var companion = Assert.Single(fleet.Entries, e => e.ObjectName == "fabrikam_vehicles.customer");
        Assert.True(companion.Delete);
        var customer = Assert.Single(fleet.Entries, e => e.ObjectName == "acme_customers.customer");
        Assert.True(customer.Read && !customer.Modify);
        Assert.Contains(fleet.Entries, e => e.ObjectType == DotFoundry.Security.Model.PermissionObjectType.Page && e.ObjectName == typeof(VehicleList).FullName && e.Execute);
        Assert.False(sets[1].IsSystem);
        Assert.Equal("Hand made", sets[1].Name);
        Assert.Empty(sets[1].Entries);

        // A new version of the extension changes the permission set: it is updated in place.
        var renamed = model.PermissionSets[0] with { Name = "Fleet management v2", Pages = [] };
        await sync.SyncAsync([renamed]);
        using var again = provider.CreateScope();
        var updated = await again.ServiceProvider.GetRequiredService<DotFoundry.Security.Model.SecurityDbContext>().PermissionSets.Include(s => s.Entries).SingleAsync(s => s.Code == "FLEET");
        Assert.Equal("Fleet management v2", updated.Name);
        Assert.Equal(fleet.Id, updated.Id);
        Assert.DoesNotContain(updated.Entries, e => e.ObjectType == DotFoundry.Security.Model.PermissionObjectType.Page);
    }
}
