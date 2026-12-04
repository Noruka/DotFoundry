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

/// <summary>Las extensiones de ejemplo SaaS (tests/Fixtures/Northwind.*): sus metadatos compilan juntos y sin errores DF.</summary>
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
        Assert.Equal(12, Model.PermissionSets.Count);   // con los dos de las páginas públicas (NW-HELPDESK-PUBLIC, NW-BOOKINGS-PUBLIC)
        // Las marcas diarias de «vencida» se quitaron: los filtros con fechas relativas («..t-1D») las sustituyen.
        Assert.Equal(["northwind.bookings:mark-no-shows", "northwind.helpdesk:sla-monitor", "northwind.subscriptions:billing-run"],
            Model.Jobs.Select(j => j.Id).Order());
        Assert.Equal(5, Model.Lifecycles.Count);
        Assert.Equal(4, Model.Startups.Count);   // el helpdesk no registra servicios
    }

    [Fact]
    public void Two_extensions_extend_the_crm_account_card_without_touching_it()
    {
        var card = Model.FindPage(typeof(AccountCard).FullName!)!;
        var support = card.Layout.Groups.Single(g => g.Caption == "Support");
        Assert.Equal([nameof(AccountSupport.SupportTier), nameof(AccountSupport.SupportEmail), nameof(AccountSupport.SupportUntil),
            nameof(AccountSupport.SupportAgent), nameof(AccountSupport.SupportAgentEmail), nameof(AccountSupport.OpenTickets)], support.Fields.Select(f => f.Property.Name));
        Assert.Equal(FieldControl.ToggleGroup, support.Fields[0].Control);
        // El helpdesk coloca con anclas (25/11/2026): Support detrás de General y los tickets delante de los contactos.
        Assert.Equal("Support", card.Layout.Groups[1].Caption);
        Assert.Equal(["Tickets", "Contacts", "Opportunities", "Activities", "Subscriptions"], card.Layout.Parts.Where(p => p.Area == PartArea.Content).Select(p => p.Caption));
        // La ficha sigue al contacto elegido con un FactBox (FromPart).
        Assert.Equal(nameof(AccountContactsPart), card.Layout.Parts.Single(p => p.PartPageType.Name == "ContactDetailsFactBox").FromPart);
        Assert.NotNull(card.FindAction("NewTicket"));
        Assert.NotNull(card.FindAction("StartTrial"));

        var list = Model.FindPage(typeof(AccountList).FullName!)!;
        var columns = list.Layout.Columns.Select(c => c.Property.Name).ToList();
        Assert.Equal(columns.IndexOf(nameof(Account.Type)) + 1, columns.IndexOf(nameof(AccountSupport.SupportTier)));
        Assert.Equal(FieldControl.Badge, list.Layout.Columns.Single(c => c.Property.Name == nameof(AccountSupport.SupportTier)).Control);

        // La tabla compartida del catálogo y las tablas por empresa que se relacionan con ella.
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
            [DotFoundry.Pages.ExtendsPage(typeof(ThingCard))] public class ThingCardMore : DotFoundry.Pages.PageExtension<Thing>
            {
                protected override void Build(DotFoundry.Pages.PageExtensionBuilder<Thing> p) => p.AddField<Thing>(t => t.Pct).After<Thing>(t => t.No)
                    .Control(DotFoundry.Pages.FieldControl.Slider).Range(0, 100, 5).Help("Help").Importance(DotFoundry.Pages.Importance.Promoted).FullWidth();
            }
            """);
        var pct = MetadataCompiler.Compile(helpdesk).Pages.Single(p => p.Name.EndsWith("ThingCard")).Layout.Groups[0].Fields[1];
        Assert.Equal((FieldControl.Slider, "Help", Importance.Promoted, true, 5d), (pct.Control, pct.Help, pct.Importance, pct.FullWidth, pct.Range!.Step));
    }
}

/// <summary>Las extensiones de ejemplo instaladas juntas en un entorno con PostgreSQL: datos de partida y reglas de negocio.</summary>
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

        // La relación y los calculados que el helpdesk añade a la cuenta del CRM con su extensión de tabla.
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var account = Table<Account>(production);
        var premium = (await tables.ListAsync(account, new ListQuery { Filters = [new ListFilter(nameof(Account.No), ListOperator.Equals, "NW-1010")] })).Items.Single();
        Assert.Equal("EVA", account.Field("AccountSupport.SupportAgent").GetValue(premium));
        Assert.Equal("eva@northwind.example", account.Field("AccountSupport.SupportAgentEmail").GetValue(premium));
        Assert.Equal(1, account.Field("AccountSupport.OpenTickets").GetValue(premium));
        var withTickets = await tables.ListAsync(account, new ListQuery { Filters = [ListFilter.Of("AccountSupport.OpenTickets", ">0")] });
        Assert.Equal(2, withTickets.Total);
    }

    private static TableMetadata Table<T>(EnvironmentRuntime environment) => environment.Models.Current.FindTable(typeof(T))!;
    private static PageMetadata Page<T>(EnvironmentRuntime environment) => environment.Models.Current.FindPage(typeof(T).FullName!)!;

    private static async Task<T> SingleAsync<T>(TableService tables, EnvironmentRuntime environment, string field, object value) where T : TableEntity
        => (T)(await tables.ListAsync(Table<T>(environment), new ListQuery { Filters = [new ListFilter(field, ListOperator.Equals, value)] })).Items.Single();

    /// <summary>Una empresa nueva por prueba: la instalación por empresa la siembra y las pruebas de la clase no se pisan.</summary>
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

        // FB-3000 es un prospecto sin suscripción: ganar su oportunidad lo hace cliente (CRM) y le abre una prueba (Suscripciones).
        var deal = await SingleAsync<Opportunity>(tables, production, "No", "FB-3000-001");
        var outcome = await runner.RunAsync(Page<OpportunityList>(production), Page<OpportunityList>(production).FindAction("MarkWon")!, ActionTarget.Rows(Table<Opportunity>(production), [deal.SystemId]));
        Assert.Contains("won", Assert.Single(outcome.Messages));
        deal = await SingleAsync<Opportunity>(tables, production, "No", "FB-3000-001");
        Assert.Equal((OpportunityStage.Won, 100, true, 12_000m), (deal.Stage, deal.Probability, deal.Closed, deal.WeightedAmount));
        Assert.Equal(AccountType.Customer, (await SingleAsync<Account>(tables, production, "No", "FB-3000")).Type);
        var trial = await SingleAsync<Subscription>(tables, production, "AccountNo", "FB-3000");
        Assert.Equal((SubscriptionStatus.Trial, "STARTER"), (trial.Status, trial.PlanCode));

        // Calculados del CRM sobre las oportunidades: lo ganado y el embudo abierto por cuenta.
        var account = await SingleAsync<Account>(tables, production, "No", "FB-3000");
        Assert.Equal((12_000m, 0m, false), (account.WonAmount, account.OpenPipeline, account.HasOpenOpportunities));
        var group = await SingleAsync<Account>(tables, production, "No", "NW-1010");
        Assert.Equal(("Northwind Group", 48_000m, true), (group.ParentName, group.OpenPipeline, group.HasOpenOpportunities));

        // Un servicio de la extensión inyectado en una acción.
        var forecast = await runner.RunAsync(Page<OpportunityList>(production), Page<OpportunityList>(production).FindAction("Forecast")!, ActionTarget.None);
        Assert.Equal(3, Assert.Single(forecast.Messages).Split(" · ").Length);

        // Validación de la tabla: una cuenta no puede ser su propia madre; el país se normaliza.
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

        // NW-1010 es Premium (lo puso la instalación del helpdesk en su tabla compañera): urgente = 1 h de respuesta y 4 de resolución.
        var premium = await SingleAsync<Account>(tables, production, "No", "NW-1010");
        Assert.Equal(SupportTier.Premium, premium.Extension<AccountSupport>().SupportTier);
        var urgent = new Ticket { Subject = "Checkout is down", AccountNo = "NW-1010", Priority = TicketPriority.Urgent };
        await tables.SaveAsync(tickets, urgent, null);
        urgent = await SingleAsync<Ticket>(tables, production, "No", urgent.No);
        Assert.Equal(urgent.OpenedAt.AddHours(4), urgent.DueAt);
        Assert.Equal(urgent.OpenedAt.AddHours(1), urgent.FirstResponseDue);
        // Una cuenta básica, con la misma prioridad, tiene cuatro veces más.
        var basic = new Ticket { Subject = "Checkout is slow", AccountNo = "FB-3000", Priority = TicketPriority.Urgent };
        await tables.SaveAsync(tickets, basic, null);
        Assert.Equal(16, ((await SingleAsync<Ticket>(tables, production, "No", basic.No)).DueAt! - urgent.OpenedAt).Value.TotalHours, 0.1);

        // La primera respuesta de un agente abre el ticket.
        await tables.SaveAsync(Table<TicketMessage>(production), new TicketMessage { TicketNo = urgent.No, Body = "Looking into it", Author = "Eva" }, null);
        urgent = await SingleAsync<Ticket>(tables, production, "No", urgent.No);
        Assert.Equal((TicketStatus.Open, 1), (urgent.Status, urgent.MessageCount));
        Assert.NotNull(urgent.FirstResponseAt);

        // El job del SLA, cinco horas después, marca el urgente como incumplido.
        clock.Advance(TimeSpan.FromHours(5));
        await session.ServiceProvider.GetRequiredService<ExtensionJobRunner>().RunAsync(production.Name, "northwind.helpdesk:sla-monitor", "Support", null, CancellationToken.None);
        Assert.True((await SingleAsync<Ticket>(tables, production, "No", urgent.No)).Breached);
        Assert.False((await SingleAsync<Ticket>(tables, production, "No", basic.No)).Breached);

        // Una cuenta con tickets abiertos no se borra (suscriptor sobre la tabla del CRM).
        var error = await Assert.ThrowsAsync<PlatformException>(() => tables.DeleteAsync(Table<Account>(production), [premium.SystemId]));
        Assert.Contains("open ticket", error.Message);

        // Resolver publica TicketResolved y el helpdesk deja una actividad en el CRM, en la misma transacción.
        await runner.RunAsync(Page<TicketList>(production), Page<TicketList>(production).FindAction("Resolve")!, ActionTarget.Rows(tickets, [urgent.SystemId]));
        urgent = await SingleAsync<Ticket>(tables, production, "No", urgent.No);
        Assert.Equal((TicketStatus.Resolved, false), (urgent.Status, urgent.IsOpen));
        Assert.Contains((await AllAsync<Activity>(session)), a => a.AccountNo == "NW-1010" && a.Subject.StartsWith($"Ticket #{urgent.No} resolved"));

        // «Assign to me» busca el agente por el usuario que actúa; sin agente, un error de negocio claro.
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
        Assert.Equal((2, 0), (launch.BlockedBy, pages.BlockedBy));   // el diseño ya está hecho

        // Empezar «Launch» con dos tareas previas sin terminar se rechaza al validar el estado.
        var blocked = await Assert.ThrowsAsync<FieldValidationException>(() => events.ValidateAsync(launch, tasks.Field("State"), TaskState.InProgress));
        Assert.Contains("2 task(s)", blocked.Message);

        // Terminar las dos (acción «Done») actualiza las dependencias y el calculado deja de contar bloqueos.
        await runner.RunAsync(Page<TaskList>(production), Page<TaskList>(production).FindAction("Done")!, ActionTarget.Rows(tasks, [pages.SystemId, content.SystemId]));
        launch = await SingleAsync<ProjectTask>(tables, production, "Title", "Launch");
        Assert.Equal(0, launch.BlockedBy);
        await events.ValidateAsync(launch, tasks.Field("State"), TaskState.InProgress);

        // Una dependencia a sí misma o en sentido contrario a una existente no se crea.
        var dependencies = Table<TaskDependency>(production);
        await Assert.ThrowsAsync<PlatformException>(() => tables.SaveAsync(dependencies, new TaskDependency { FromTaskNo = launch.No, ToTaskNo = launch.No }, null));
        await Assert.ThrowsAsync<PlatformException>(() => tables.SaveAsync(dependencies, new TaskDependency { FromTaskNo = launch.No, ToTaskNo = pages.No }, null));

        // Calculados del proyecto y el servicio de carga de trabajo.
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

        // Duración, margen y precio del servicio; «Consultation» exige confirmación, la sala no.
        var consult = new Booking { ResourceCode = "DR-LOPEZ", ServiceCode = "CONSULT", Date = day, StartTime = new(11, 0), CustomerName = "Ana" };
        await tables.SaveAsync(bookings, consult, null);
        consult = await SingleAsync<Booking>(tables, production, "No", consult.No);
        Assert.Equal((new TimeOnly(11, 40), 60m, BookingStatus.Requested, "Dr. López"), (consult.EndTime, consult.Price, consult.Status, consult.ResourceName));
        var room = new Booking { ResourceCode = "ROOM-A", ServiceCode = "MEET-1H", Date = day, StartTime = new(9, 0), CustomerName = "Team", Attendees = 4 };
        await tables.SaveAsync(bookings, room, null);
        Assert.Equal((BookingStatus.Confirmed, 100m), ((await SingleAsync<Booking>(tables, production, "No", room.No)).Status, (await SingleAsync<Booking>(tables, production, "No", room.No)).Price));

        // Solape, fuera de horario, servicio que el recurso no presta y aforo.
        async Task<string> Rejected(Booking booking) => (await Assert.ThrowsAsync<PlatformException>(() => tables.SaveAsync(bookings, booking, null))).Message;
        Assert.Contains("already booked", await Rejected(new Booking { ResourceCode = "DR-LOPEZ", ServiceCode = "CONSULT", Date = day, StartTime = new(11, 30), CustomerName = "Luis" }));
        Assert.Contains("is open from", await Rejected(new Booking { ResourceCode = "DR-LOPEZ", ServiceCode = "CONSULT", Date = day, StartTime = new(16, 50), CustomerName = "Luis" }));
        Assert.Contains("does not offer", await Rejected(new Booking { ResourceCode = "DR-LOPEZ", ServiceCode = "MEET-1H", Date = day, StartTime = new(13, 0), CustomerName = "Luis" }));
        Assert.Contains("holds 8 people", await Rejected(new Booking { ResourceCode = "ROOM-A", ServiceCode = "MEET-1H", Date = day, StartTime = new(12, 0), CustomerName = "All hands", Attendees = 30 }));

        // Cancelada, el hueco queda libre.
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

        // Business con 25 puestos: 99 + 15 × 8 = 219 al mes. Consumo de 140.000 llamadas, 100.000 incluidas: 40 × 0,40 = 16.
        var active = await SingleAsync<Subscription>(tables, production, "AccountNo", "NW-1010");
        Assert.Equal((219m, 219m), (active.PeriodPrice, active.Mrr));
        await jobs.RunAsync(production.Name, "northwind.subscriptions:billing-run", "Billing", null, CancellationToken.None);
        var invoice = (await AllAsync<SubscriptionInvoice>(session)).Single();
        Assert.Equal((219m, 16m, 235m, InvoiceStatus.Issued), (invoice.SubscriptionAmount, invoice.UsageAmount, invoice.Amount, invoice.Status));
        active = await SingleAsync<Subscription>(tables, production, "AccountNo", "NW-1010");
        Assert.Equal((235m, 235m, 0m), (active.Invoiced, active.Outstanding, active.UnbilledUsage));
        Assert.True(active.NextBillingDate > DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));

        // Diez días después termina la prueba de CT-2000 (empezó hace cinco, dura catorce) y se factura su primer periodo.
        clock.Advance(TimeSpan.FromDays(10));
        await jobs.RunAsync(production.Name, "northwind.subscriptions:billing-run", "Billing", null, CancellationToken.None);
        var trial = await SingleAsync<Subscription>(tables, production, "AccountNo", "CT-2000");
        Assert.Equal((SubscriptionStatus.Active, 29m), (trial.Status, trial.Mrr));
        Assert.Equal(2, (await AllAsync<SubscriptionInvoice>(session)).Count);

        // A los veinte días la primera factura sigue sin pagar: la suscripción pasa a «Past due»; pagarla la devuelve a activa.
        clock.Advance(TimeSpan.FromDays(10));
        await jobs.RunAsync(production.Name, "northwind.subscriptions:billing-run", "Billing", null, CancellationToken.None);
        Assert.Equal(SubscriptionStatus.PastDue, (await SingleAsync<Subscription>(tables, production, "AccountNo", "NW-1010")).Status);
        var runner = session.ServiceProvider.GetRequiredService<PageActionRunner>();
        var invoices = Page<SubscriptionInvoiceList>(production);
        await runner.RunAsync(invoices, invoices.FindAction("MarkPaid")!, ActionTarget.Rows(Table<SubscriptionInvoice>(production), [invoice.SystemId]));
        Assert.Equal(SubscriptionStatus.Active, (await SingleAsync<Subscription>(tables, production, "AccountNo", "NW-1010")).Status);

        // El catálogo es común al entorno: una empresa nueva ve los mismos planes sin sembrarlos otra vez.
        await using var other = await CompanyAsync(provider, production, "Billing2");
        Assert.Equal(3, (await AllAsync<Plan>(other)).Count);
    }
}
