using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Northwind.Bookings;
using Northwind.Crm;
using Northwind.Helpdesk;
using Northwind.Projects;
using Northwind.Subscriptions;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// The SaaS sample extensions (tests/Fixtures/Northwind.*): their metadata compiles together without DF errors.
/// </summary>
public class SampleExtensionsCompilerTests
{
    internal static readonly System.Reflection.Assembly[] Assemblies = [typeof(Account).Assembly, typeof(Ticket).Assembly, typeof(Project).Assembly, typeof(Booking).Assembly, typeof(Subscription).Assembly];

    private static readonly MetadataModel Model = MetadataCompiler.Compile(Assemblies);

    [Fact]
    public void The_sample_extensions_compile_together_in_dependency_order()
    {
        var order = Model.Extensions.Select(e => e.Id).ToList();
        Assert.True(order.IndexOf("northwind.crm") < order.IndexOf("northwind.helpdesk"));
        Assert.True(order.IndexOf("northwind.crm") < order.IndexOf("northwind.subscriptions"));
        Assert.Equal(["NW BILLING", "NW FRONT DESK", "NW PROJECTS", "NW SALES", "NW SUPPORT"], Model.RoleCenters.Select(r => r.Profile!.Code).Order());
        Assert.Equal(12, Model.PermissionSets.Count);   // including the two for public pages (NW-HELPDESK-PUBLIC, NW-BOOKINGS-PUBLIC)
        // There are no daily "overdue" flags: filters with relative dates ("..t-1D") replace them.
        Assert.Equal(["northwind.bookings:mark-no-shows", "northwind.helpdesk:sla-monitor", "northwind.subscriptions:billing-run"],
            Model.Jobs.Select(j => j.Id).Order());
        Assert.Equal(5, Model.Lifecycles.Count);
        Assert.Equal(4, Model.Startups.Count);   // the helpdesk registers no services
    }

    [Fact]
    public void Two_extensions_extend_the_crm_account_card_without_touching_it()
    {
        var card = Model.FindPage(typeof(AccountCard).FullName!)!;
        var support = card.Layout.Groups.Single(g => g.Caption == "Support");
        Assert.Equal([nameof(AccountSupport.SupportTier), nameof(AccountSupport.SupportEmail), nameof(AccountSupport.SupportUntil),
            nameof(AccountSupport.SupportAgent), nameof(AccountSupport.SupportAgentEmail), nameof(AccountSupport.OpenTickets)], support.Fields.Select(f => f.Property.Name));
        Assert.Equal(FieldControl.ToggleGroup, support.Fields[0].Control);
        // The helpdesk places with anchors: Support after General and the tickets before the contacts.
        Assert.Equal("Support", card.Layout.Groups[1].Caption);
        Assert.Equal(["Tickets", "Contacts", "Opportunities", "Activities", "Subscriptions"], card.Layout.Parts.Where(p => p.Area == PartArea.Content).Select(p => p.Caption));
        // The card follows the selected contact with a FactBox (FromPart).
        Assert.Equal(nameof(AccountContactsPart), card.Layout.Parts.Single(p => p.PartPageType.Name == "ContactDetailsFactBox").FromPart);
        Assert.NotNull(card.FindAction("NewTicket"));
        Assert.NotNull(card.FindAction("StartTrial"));

        var list = Model.FindPage(typeof(AccountList).FullName!)!;
        var columns = list.Layout.Columns.Select(c => c.Property.Name).ToList();
        Assert.Equal(columns.IndexOf(nameof(Account.Type)) + 1, columns.IndexOf(nameof(AccountSupport.SupportTier)));
        Assert.Equal(FieldControl.Badge, list.Layout.Columns.Single(c => c.Property.Name == nameof(AccountSupport.SupportTier)).Control);

        // The shared catalog table and the per-company tables related to it.
        Assert.False(Model.FindTable(typeof(Plan))!.DataPerCompany);
        Assert.True(Model.FindTable(typeof(Subscription))!.DataPerCompany);
    }

    [Fact]
    public void A_page_extension_field_takes_the_same_options_as_a_page_field()
    {
        var helpdesk = DynamicAssembly.Compile("x.placed", """
            [DotFoundry.Tables.Table("thing")] public class Thing : DotFoundry.Tables.TableEntity
            {
                [System.ComponentModel.DataAnnotations.Key, DotFoundry.Tables.Field("no")] public int No { get; set; }
                [DotFoundry.Tables.Field("pct")] public int Pct { get; set; }
            }
            [DotFoundry.Pages.Page] public class ThingCard : DotFoundry.Pages.CardPage<Thing>
            {
                protected override void Build(DotFoundry.Pages.CardBuilder<Thing> c) => c.Group("G", g => g.Field(t => t.No));
            }
            [DotFoundry.Pages.ExtendsPage<ThingCard>] public class ThingCardMore : DotFoundry.Pages.PageExtension<Thing>
            {
                protected override void Build(DotFoundry.Pages.PageExtensionBuilder<Thing> p) => p.AddField<Thing>(t => t.Pct).After<Thing>(t => t.No)
                    .Control(DotFoundry.Pages.FieldControl.Slider).Range(0, 100, 5).Help("Help").Importance(DotFoundry.Pages.Importance.Promoted).FullWidth();
            }
            """);
        var pct = MetadataCompiler.Compile(helpdesk).Pages.Single(p => p.Name.EndsWith("ThingCard")).Layout.Groups[0].Fields[1];
        Assert.Equal((FieldControl.Slider, "Help", Importance.Promoted, true, 5d), (pct.Control, pct.Help, pct.Importance, pct.FullWidth, pct.Range!.Step));
    }
}

/// <summary>
/// The sample extensions installed together in a PostgreSQL environment: seed data and business rules.
/// </summary>
public class SampleExtensionsRuntimeTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static async Task<(ServiceProvider Provider, EnvironmentRuntime Environment)> StartAsync(PostgresFixture pg, TimeProvider clock)
    {
        var provider = PlatformServices.Build(pg, clock, SampleExtensionsCompilerTests.Assemblies);
        var registry = await PlatformServices.StartAsync(provider);
        return (provider, registry.Environments.Single(e => e.Name == "production"));
    }

    private static async Task<List<T>> AllAsync<T>(AsyncServiceScope session) where T : TableEntity
    {
        await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
        return await context.Set<T>().AsNoTracking().ToListAsync();
    }

    [Fact]
    public async Task The_samples_install_in_dependency_order_and_seed_each_company()
    {
        pg.SkipIfUnavailable();
        var (provider, production) = await StartAsync(pg, TimeProvider.System);
        await using var _ = provider;
        await using var session = PlatformServices.Session(provider, production, "Main");

        Assert.Equal(5, (await AllAsync<Account>(session)).Count);
        Assert.Equal(3, (await AllAsync<Opportunity>(session)).Count);
        var tickets = await AllAsync<Ticket>(session);
        Assert.Equal(2, tickets.Count);
        Assert.All(tickets, t => Assert.NotNull(t.DueAt));
        Assert.Equal(4, (await AllAsync<ProjectTask>(session)).Count);
        Assert.Equal(3, (await AllAsync<TaskDependency>(session)).Count);
        Assert.Equal(3, (await AllAsync<Booking>(session)).Count);
        Assert.Equal(3, (await AllAsync<Plan>(session)).Count);
        Assert.Equal(2, (await AllAsync<Subscription>(session)).Count);

        // The relation and FlowFields the helpdesk adds to the CRM account with its table extension.
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var account = Table<Account>(production);
        var premium = (await tables.ListAsync(account, new ListQuery { Filters = [new ListFilter(nameof(Account.No), ListOperator.Equals, "NW-1010")] })).Items.Single();
        Assert.Equal("EVA", account.Field("AccountSupport.SupportAgent").GetValue(premium));
        Assert.Equal("eva@northwind.example", account.Field("AccountSupport.SupportAgentEmail").GetValue(premium));
        Assert.Equal(1, account.Field("AccountSupport.OpenTickets").GetValue(premium));
        var withTickets = await tables.ListAsync(account, new ListQuery { Filters = [ListFilter.Of("AccountSupport.OpenTickets", ">0")] });
        Assert.Equal(2, withTickets.Total);
    }

    [Fact]
    public async Task A_synchronous_query_on_a_circuit_thread_saves_pending_rows_whose_subscribers_await()
    {
        pg.SkipIfUnavailable();
        var (provider, production) = await StartAsync(pg, TimeProvider.System);
        await using var _ = provider;
        await using var session = await CompanyAsync(provider, production, "Circuit");
        var factory = session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();

        // Like an install step run from the Extensions page: a synchronous LINQ query saves the pending ticket first, and
        // the ticket's OnBeforeInsert subscriber awaits the database, on a thread that runs continuations one at a time.
        await SingleThreadSynchronizationContext.RunAsync(async () =>
        {
            await using var unit = await UnitOfWorkScope.BeginAsync(factory);
            await using (var execution = ExtensionExecution.Begin(unit.Context, session.ServiceProvider, production.Services))
            {
                execution.Data.Add(new Ticket { Subject = "Saved by a query", AccountNo = "NW-1010", Priority = TicketPriority.Urgent });
                var ticket = execution.Data.Query<Ticket>().Single(t => t.Subject == "Saved by a query");
                Assert.Equal(ticket.OpenedAt.AddHours(4), ticket.DueAt);
            }
            await unit.CompleteAsync();
        }, TimeSpan.FromMinutes(1));
        Assert.Contains(await AllAsync<Ticket>(session), t => t.Subject == "Saved by a query");
    }

    private static TableMetadata Table<T>(EnvironmentRuntime environment) => environment.Models.Current.FindTable(typeof(T))!;
    private static PageMetadata Page<T>(EnvironmentRuntime environment) => environment.Models.Current.FindPage(typeof(T).FullName!)!;

    private static async Task<T> SingleAsync<T>(TableService tables, EnvironmentRuntime environment, string field, object value) where T : TableEntity
        => (T)(await tables.ListAsync(Table<T>(environment), new ListQuery { Filters = [new ListFilter(field, ListOperator.Equals, value)] })).Items.Single();

    /// <summary>
    /// A new company per test: the per-company installation seeds it and the class's tests do not interfere.
    /// </summary>
    private static async Task<AsyncServiceScope> CompanyAsync(ServiceProvider provider, EnvironmentRuntime environment, string company)
    {
        await using (var admin = PlatformServices.Session(provider, environment, company: null))
            await admin.ServiceProvider.GetRequiredService<CompanyService>().CreateAsync(company, company);
        return PlatformServices.Session(provider, environment, company);
    }

    [Fact]
    public async Task Winning_an_opportunity_converts_the_account_and_opens_a_trial_in_another_extension()
    {
        pg.SkipIfUnavailable();
        var (provider, production) = await StartAsync(pg, new FakeTimeProvider(DateTimeOffset.UtcNow));
        await using var _ = provider;
        await using var session = await CompanyAsync(provider, production, "Crm");
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var runner = session.ServiceProvider.GetRequiredService<PageActionRunner>();

        // FB-3000 is a prospect without a subscription: winning its opportunity makes it a customer (CRM) and starts a
        // trial (Subscriptions).
        var deal = await SingleAsync<Opportunity>(tables, production, "No", "FB-3000-001");
        var outcome = await runner.RunAsync(Page<OpportunityList>(production), Page<OpportunityList>(production).FindAction("MarkWon")!, ActionTarget.Rows(Table<Opportunity>(production), [deal.SystemId]));
        Assert.Contains("won", Assert.Single(outcome.Messages));
        deal = await SingleAsync<Opportunity>(tables, production, "No", "FB-3000-001");
        Assert.Equal((OpportunityStage.Won, 100, true, 12_000m), (deal.Stage, deal.Probability, deal.Closed, deal.WeightedAmount));
        Assert.Equal(AccountType.Customer, (await SingleAsync<Account>(tables, production, "No", "FB-3000")).Type);
        var trial = await SingleAsync<Subscription>(tables, production, "AccountNo", "FB-3000");
        Assert.Equal((SubscriptionStatus.Trial, "STARTER"), (trial.Status, trial.PlanCode));

        // CRM FlowFields over opportunities: won amount and open pipeline per account.
        var account = await SingleAsync<Account>(tables, production, "No", "FB-3000");
        Assert.Equal((12_000m, 0m, false), (account.WonAmount, account.OpenPipeline, account.HasOpenOpportunities));
        var group = await SingleAsync<Account>(tables, production, "No", "NW-1010");
        Assert.Equal(("Northwind Group", 48_000m, true), (group.ParentName, group.OpenPipeline, group.HasOpenOpportunities));

        // An extension service injected into an action.
        var forecast = await runner.RunAsync(Page<OpportunityList>(production), Page<OpportunityList>(production).FindAction("Forecast")!, ActionTarget.None);
        Assert.Equal(3, Assert.Single(forecast.Messages).Split(" · ").Length);

        // Table validation: an account cannot be its own parent; the country is normalized.
        Assert.Throws<FieldValidationException>(() => EntityTools.Validate(group, Table<Account>(production).Field("ParentNo"), "NW-1010"));
        EntityTools.Validate(group, Table<Account>(production).Field("Country"), "es");
        Assert.Equal("ES", group.Country);
    }

    [Fact]
    public async Task Tickets_get_their_sla_from_the_account_tier_and_resolving_logs_a_crm_activity()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var (provider, production) = await StartAsync(pg, clock);
        await using var _ = provider;
        await using var session = await CompanyAsync(provider, production, "Support");
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var runner = session.ServiceProvider.GetRequiredService<PageActionRunner>();
        var tickets = Table<Ticket>(production);

        // NW-1010 is Premium (set by the helpdesk installation in its companion table): urgent = 1 h response, 4 h
        // resolution.
        var premium = await SingleAsync<Account>(tables, production, "No", "NW-1010");
        Assert.Equal(SupportTier.Premium, premium.Extension<AccountSupport>().SupportTier);
        var urgent = new Ticket { Subject = "Checkout is down", AccountNo = "NW-1010", Priority = TicketPriority.Urgent };
        await tables.SaveAsync(tickets, urgent, null);
        urgent = await SingleAsync<Ticket>(tables, production, "No", urgent.No);
        Assert.Equal(urgent.OpenedAt.AddHours(4), urgent.DueAt);
        Assert.Equal(urgent.OpenedAt.AddHours(1), urgent.FirstResponseDue);
        // A basic account, with the same priority, gets four times as much.
        var basic = new Ticket { Subject = "Checkout is slow", AccountNo = "FB-3000", Priority = TicketPriority.Urgent };
        await tables.SaveAsync(tickets, basic, null);
        Assert.Equal(16, ((await SingleAsync<Ticket>(tables, production, "No", basic.No)).DueAt! - urgent.OpenedAt).Value.TotalHours, 0.1);

        // An agent's first response opens the ticket.
        await tables.SaveAsync(Table<TicketMessage>(production), new TicketMessage { TicketNo = urgent.No, Body = "Looking into it", Author = "Eva" }, null);
        urgent = await SingleAsync<Ticket>(tables, production, "No", urgent.No);
        Assert.Equal((TicketStatus.Open, 1), (urgent.Status, urgent.MessageCount));
        Assert.NotNull(urgent.FirstResponseAt);

        // The SLA job, five hours later, marks the urgent ticket as breached.
        clock.Advance(TimeSpan.FromHours(5));
        await session.ServiceProvider.GetRequiredService<ExtensionJobRunner>().RunAsync(production.Name, "northwind.helpdesk:sla-monitor", "Support", null, CancellationToken.None);
        Assert.True((await SingleAsync<Ticket>(tables, production, "No", urgent.No)).Breached);
        Assert.False((await SingleAsync<Ticket>(tables, production, "No", basic.No)).Breached);

        // An account with open tickets cannot be deleted (subscriber on the CRM table).
        var error = await Assert.ThrowsAsync<PlatformException>(() => tables.DeleteAsync(Table<Account>(production), [premium.SystemId]));
        Assert.Contains("open ticket", error.Message);

        // Resolving publishes TicketResolved and the helpdesk leaves an activity in the CRM, in the same transaction.
        await runner.RunAsync(Page<TicketList>(production), Page<TicketList>(production).FindAction("Resolve")!, ActionTarget.Rows(tickets, [urgent.SystemId]));
        urgent = await SingleAsync<Ticket>(tables, production, "No", urgent.No);
        Assert.Equal((TicketStatus.Resolved, false), (urgent.Status, urgent.IsOpen));
        Assert.Contains((await AllAsync<Activity>(session)), a => a.AccountNo == "NW-1010" && a.Subject.StartsWith($"Ticket #{urgent.No} resolved"));

        // "Assign to me" finds the agent by the current user; without an agent, a clear business error.
        var assign = await Assert.ThrowsAsync<PlatformException>(() => runner.RunAsync(Page<TicketList>(production), Page<TicketList>(production).FindAction("AssignToMe")!, ActionTarget.Rows(tickets, [basic.SystemId])));
        Assert.Contains("no active agent", assign.Message);
    }

    [Fact]
    public async Task Task_dependencies_block_work_until_the_previous_task_is_done()
    {
        pg.SkipIfUnavailable();
        var (provider, production) = await StartAsync(pg, new FakeTimeProvider(DateTimeOffset.UtcNow));
        await using var _ = provider;
        await using var session = await CompanyAsync(provider, production, "Projects");
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var runner = session.ServiceProvider.GetRequiredService<PageActionRunner>();
        var events = session.ServiceProvider.GetRequiredService<EventDispatcher>();
        var tasks = Table<ProjectTask>(production);

        var launch = await SingleAsync<ProjectTask>(tables, production, "Title", "Launch");
        var pages = await SingleAsync<ProjectTask>(tables, production, "Title", "Build pages");
        var content = await SingleAsync<ProjectTask>(tables, production, "Title", "Migrate content");
        Assert.Equal((2, 0), (launch.BlockedBy, pages.BlockedBy));   // the design is already done

        // Starting "Launch" with two unfinished predecessors is rejected when validating the status.
        var blocked = await Assert.ThrowsAsync<FieldValidationException>(() => events.ValidateAsync(launch, tasks.Field("State"), TaskState.InProgress));
        Assert.Contains("2 task(s)", blocked.Message);

        // Finishing both ("Done" action) updates the dependencies and the FlowField stops counting blocks.
        await runner.RunAsync(Page<TaskList>(production), Page<TaskList>(production).FindAction("Done")!, ActionTarget.Rows(tasks, [pages.SystemId, content.SystemId]));
        launch = await SingleAsync<ProjectTask>(tables, production, "Title", "Launch");
        Assert.Equal(0, launch.BlockedBy);
        await events.ValidateAsync(launch, tasks.Field("State"), TaskState.InProgress);

        // A self-dependency or one opposite to an existing one is not created.
        var dependencies = Table<TaskDependency>(production);
        await Assert.ThrowsAsync<PlatformException>(() => tables.SaveAsync(dependencies, new TaskDependency { FromTaskNo = launch.No, ToTaskNo = launch.No }, null));
        await Assert.ThrowsAsync<PlatformException>(() => tables.SaveAsync(dependencies, new TaskDependency { FromTaskNo = launch.No, ToTaskNo = pages.No }, null));

        // Project FlowFields and the workload service.
        var project = await SingleAsync<Project>(tables, production, "Code", "WEB-2026");
        Assert.Equal((4, 1, 13.5m), (project.TaskCount, project.OpenTasks, project.HoursLogged));
        Assert.Equal(75, project.Progress!.Value, 1);   // (100 + 100 + 100 + 0) / 4
        var workload = await runner.RunAsync(Page<ProjectList>(production), Page<ProjectList>(production).FindAction("Workload")!, ActionTarget.None);
        Assert.Equal("Ana: 8.0 h", Assert.Single(workload.Messages));
    }

    [Fact]
    public async Task Bookings_take_their_length_from_the_service_and_never_overlap()
    {
        pg.SkipIfUnavailable();
        var (provider, production) = await StartAsync(pg, new FakeTimeProvider(DateTimeOffset.UtcNow));
        await using var _ = provider;
        await using var session = await CompanyAsync(provider, production, "Desk");
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var bookings = Table<Booking>(production);
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);

        // Service duration, buffer and price; "Consultation" requires confirmation, the room does not.
        var consult = new Booking { ResourceCode = "DR-LOPEZ", ServiceCode = "CONSULT", Date = day, StartTime = new(11, 0), CustomerName = "Ana" };
        await tables.SaveAsync(bookings, consult, null);
        consult = await SingleAsync<Booking>(tables, production, "No", consult.No);
        Assert.Equal((new TimeOnly(11, 40), 60m, BookingStatus.Requested, "Dr. López"), (consult.EndTime, consult.Price, consult.Status, consult.ResourceName));
        var room = new Booking { ResourceCode = "ROOM-A", ServiceCode = "MEET-1H", Date = day, StartTime = new(9, 0), CustomerName = "Team", Attendees = 4 };
        await tables.SaveAsync(bookings, room, null);
        Assert.Equal((BookingStatus.Confirmed, 100m), ((await SingleAsync<Booking>(tables, production, "No", room.No)).Status, (await SingleAsync<Booking>(tables, production, "No", room.No)).Price));

        // Overlap, outside opening hours, a service the resource does not provide, and capacity.
        async Task<string> Rejected(Booking booking) => (await Assert.ThrowsAsync<PlatformException>(() => tables.SaveAsync(bookings, booking, null))).Message;
        Assert.Contains("already booked", await Rejected(new Booking { ResourceCode = "DR-LOPEZ", ServiceCode = "CONSULT", Date = day, StartTime = new(11, 30), CustomerName = "Luis" }));
        Assert.Contains("is open from", await Rejected(new Booking { ResourceCode = "DR-LOPEZ", ServiceCode = "CONSULT", Date = day, StartTime = new(16, 50), CustomerName = "Luis" }));
        Assert.Contains("does not offer", await Rejected(new Booking { ResourceCode = "DR-LOPEZ", ServiceCode = "MEET-1H", Date = day, StartTime = new(13, 0), CustomerName = "Luis" }));
        Assert.Contains("holds 8 people", await Rejected(new Booking { ResourceCode = "ROOM-A", ServiceCode = "MEET-1H", Date = day, StartTime = new(12, 0), CustomerName = "All hands", Attendees = 30 }));

        // Once canceled, the slot is free again.
        var cancel = await tables.FindAsync(bookings, consult.SystemId);
        ((Booking)cancel!.Entity).SetStatus(BookingStatus.Cancelled);
        await tables.SaveAsync(bookings, cancel.Entity, cancel.Version);
        await tables.SaveAsync(bookings, new Booking { ResourceCode = "DR-LOPEZ", ServiceCode = "CONSULT", Date = day, StartTime = new(11, 30), CustomerName = "Luis" }, null);
    }

    [Fact]
    public async Task The_billing_run_activates_trials_invoices_usage_and_flags_unpaid_subscriptions()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var (provider, production) = await StartAsync(pg, clock);
        await using var _ = provider;
        await using var session = await CompanyAsync(provider, production, "Billing");
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var jobs = session.ServiceProvider.GetRequiredService<ExtensionJobRunner>();

        // Business with 25 seats: 99 + 15 × 8 = 219 per month.
        // Usage of 140,000 calls, 100,000 included: 40 × 0.40 = 16.
        var active = await SingleAsync<Subscription>(tables, production, "AccountNo", "NW-1010");
        Assert.Equal((219m, 219m), (active.PeriodPrice, active.Mrr));
        await jobs.RunAsync(production.Name, "northwind.subscriptions:billing-run", "Billing", null, CancellationToken.None);
        var invoice = (await AllAsync<SubscriptionInvoice>(session)).Single();
        Assert.Equal((219m, 16m, 235m, InvoiceStatus.Issued), (invoice.SubscriptionAmount, invoice.UsageAmount, invoice.Amount, invoice.Status));
        active = await SingleAsync<Subscription>(tables, production, "AccountNo", "NW-1010");
        Assert.Equal((235m, 235m, 0m), (active.Invoiced, active.Outstanding, active.UnbilledUsage));
        Assert.True(active.NextBillingDate > DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));

        // Ten days later CT-2000's trial ends (started five days ago, lasts fourteen) and its first period is invoiced.
        clock.Advance(TimeSpan.FromDays(10));
        await jobs.RunAsync(production.Name, "northwind.subscriptions:billing-run", "Billing", null, CancellationToken.None);
        var trial = await SingleAsync<Subscription>(tables, production, "AccountNo", "CT-2000");
        Assert.Equal((SubscriptionStatus.Active, 29m), (trial.Status, trial.Mrr));
        Assert.Equal(2, (await AllAsync<SubscriptionInvoice>(session)).Count);

        // After twenty days the first invoice is still unpaid: the subscription becomes "Past due"; paying returns it
        // to active.
        clock.Advance(TimeSpan.FromDays(10));
        await jobs.RunAsync(production.Name, "northwind.subscriptions:billing-run", "Billing", null, CancellationToken.None);
        Assert.Equal(SubscriptionStatus.PastDue, (await SingleAsync<Subscription>(tables, production, "AccountNo", "NW-1010")).Status);
        var runner = session.ServiceProvider.GetRequiredService<PageActionRunner>();
        var invoices = Page<SubscriptionInvoiceList>(production);
        await runner.RunAsync(invoices, invoices.FindAction("MarkPaid")!, ActionTarget.Rows(Table<SubscriptionInvoice>(production), [invoice.SystemId]));
        Assert.Equal(SubscriptionStatus.Active, (await SingleAsync<Subscription>(tables, production, "AccountNo", "NW-1010")).Status);

        // The catalog is shared by the environment: a new company sees the same plans without seeding them again.
        await using var other = await CompanyAsync(provider, production, "Billing2");
        Assert.Equal(3, (await AllAsync<Plan>(other)).Count);
    }
}
