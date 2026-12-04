using Northwind.Crm;
using DotFoundry.Events;
using DotFoundry.Pages;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Helpdesk;

[Page(UsageCategory.Lists), Caption("Tickets")]
public class TicketList : ListPage<Ticket>
{
    protected override void Build(ListBuilder<Ticket> list)
    {
        list.Column(t => t.No).Width(90);
        list.Column(t => t.Subject);
        list.Column(t => t.AccountName);
        list.Column(t => t.Priority).Control(FieldControl.Badge).Width(110);
        list.Column(t => t.Status).Control(FieldControl.Badge).Width(170);
        list.Column(t => t.AgentName);
        list.Column(t => t.DueAt).Style<Ticket>(t => t.Breached ? FieldStyle.Unfavorable : FieldStyle.Standard);
        list.Column(t => t.MessageCount).Width(110);
        list.FilterField(t => t.Breached);
        list.FilterField(t => t.Channel);
        list.FilterField(t => t.Categories);
        list.CardPage<TicketCard>();
        list.OrderBy(t => t.No, descending: true);
        list.Attachments();
        list.Paging(PagingMode.InfiniteScroll);
        list.View("My tickets", v => v.Where(t => t.Status, Ticket.OpenFilter).Where(t => t.AgentUser, "%me"));
        list.View("Open", v => v.Where(t => t.Status, Ticket.OpenFilter));
        list.View("Breached", v => v.Where(t => t.Status, Ticket.OpenFilter).Where(t => t.Breached, "Yes"));
        list.View("Resolved this week", v => v.Where(t => t.ResolvedAt, "-CW..CW"));
        list.FactBox<TicketSlaFactBox>();
        list.FactBox<TicketMessagesPart>().Caption("Conversation").Link<TicketMessage>(m => m.TicketNo, t => t.No);
    }

    [PageAction("Assign to me", Icon = "user-check", Promoted = true, Permission = "Modify")]
    public void AssignToMe(IQueryable<Ticket> selected, ActionContext<Ticket> context)
        => TicketWork.Assign(selected, context);

    [PageAction("Escalate", Icon = "arrow-up-circle", Group = "Triage", Permission = "Modify")]
    public void Escalate(IQueryable<Ticket> selected)
    {
        foreach (var ticket in selected.Where(t => !Ticket.Done.Contains(t.Status) && t.Priority < TicketPriority.Urgent))
            ticket.Priority++;
    }

    [PageAction("Resolve", Icon = "circle-check", Group = "Triage", Confirm = "Resolve {count} ticket(s)?", Permission = "Modify")]
    public async Task Resolve(IQueryable<Ticket> selected, ActionContext<Ticket> context, IEventPublisher events, TimeProvider clock)
        => await TicketWork.ResolveAsync(selected.ToList(), context, events, clock);

    [PageAction("SLA report", Icon = "timer", Area = ActionArea.Reports)]
    public void SlaReport(ActionContext<Ticket> context)
    {
        var tickets = context.Data.Query<Ticket>();
        var resolved = tickets.Count(t => Ticket.Done.Contains(t.Status));
        var breached = tickets.Count(t => t.Breached);
        var rate = resolved == 0 ? 100 : Math.Round(100m * (resolved - tickets.Count(t => Ticket.Done.Contains(t.Status) && t.Breached)) / resolved, 1);
        context.Message(T("{0} open, {1} resolved, {2} breached; {3}% of the resolved met their SLA.", tickets.Count(t => !Ticket.Done.Contains(t.Status)), resolved, breached, rate));
    }

    [PageAction("SLA policies", Icon = "timer-reset", Area = ActionArea.Related)]
    public void OpenPolicies(ActionContext<Ticket> context) => context.Open<SlaPolicyList>();
}

[Page, Caption("Ticket")]
public class TicketCard : CardPage<Ticket>
{
    protected override void Build(CardBuilder<Ticket> card)
    {
        card.Layout(CardLayout.FastTabs);
        card.Group("Ticket", g =>
        {
            g.Field(t => t.No);
            g.Field(t => t.Subject).Importance(Importance.Promoted).FullWidth();
            g.Field(t => t.AccountNo).Importance(Importance.Promoted);
            g.Field(t => t.ContactNo);
            g.Field(t => t.Channel).Control(FieldControl.Radio);
            g.Field(t => t.Categories).Control(FieldControl.Tags);
        });
        card.Group("Handling", g =>
        {
            g.Field(t => t.Status).Control(FieldControl.ToggleGroup).FullWidth().Importance(Importance.Promoted);
            g.Field(t => t.Priority).Control(FieldControl.ToggleGroup).Importance(Importance.Promoted);
            g.Field(t => t.AgentCode);
            g.Field(t => t.Satisfaction).Control(FieldControl.Rating).Range(0, 5).Help("Filled in when the customer rates the resolution.");
        });
        card.Group("Description", g =>
        {
            g.Columns(1);
            g.Field(t => t.Description).Control(FieldControl.RichText).Placeholder("What happened, and how to reproduce it…");
        });
        card.Group("SLA", g =>
        {
            g.Collapsed();
            g.Field(t => t.OpenedAt).ReadOnly();
            g.Field(t => t.FirstResponseDue).ReadOnly();
            g.Field(t => t.FirstResponseAt).ReadOnly();
            g.Field(t => t.DueAt).ReadOnly().Style<Ticket>(t => t.Breached ? FieldStyle.Unfavorable : FieldStyle.Favorable);
            g.Field(t => t.ResolvedAt).ReadOnly();
            g.Field(t => t.Breached).ReadOnly();
        });
        card.Part<TicketMessagesPart>().Caption("Conversation").Link<TicketMessage>(m => m.TicketNo, t => t.No);
        card.FactBox<TicketSlaFactBox>();
        card.FactBox<TicketAccountFactBox>().Link<Account>(a => a.No, t => t.AccountNo);
        // Capturas, registros o contratos que acompañan al ticket.
        card.Attachments();
    }

    [PageAction("Assign to me", Icon = "user-check", Promoted = true, Permission = "Modify")]
    public void AssignToMe(Ticket ticket, ActionContext<Ticket> context) => TicketWork.Assign(new[] { ticket }.AsQueryable(), context);

    [PageAction("Resolve", Icon = "circle-check", Promoted = true, Permission = "Modify")]
    public async Task Resolve(Ticket ticket, ActionContext<Ticket> context, IEventPublisher events, TimeProvider clock)
        => await TicketWork.ResolveAsync([ticket], context, events, clock);

    [PageAction("Reopen", Icon = "rotate-ccw", Permission = "Modify")]
    public void Reopen(Ticket ticket, TimeProvider clock) => ticket.SetStatus(TicketStatus.Open, clock.GetUtcNow());

    [PageAction("Account", Icon = "building-2", Area = ActionArea.Related)]
    public void OpenAccount(Ticket ticket, ActionContext<Ticket> context)
    {
        var account = context.Data.Query<Account>().First(a => a.No == ticket.AccountNo);
        context.Open<AccountCard>(account);
    }
}

[Page, Caption("SLA")]
public class TicketSlaFactBox : FactBoxPage<Ticket>
{
    protected override void Build(FactBoxBuilder<Ticket> factBox)
    {
        factBox.Field(t => t.Status);
        factBox.Field(t => t.Priority);
        factBox.Field(t => t.OpenedAt);
        factBox.Field(t => t.FirstResponseDue);
        factBox.Field(t => t.DueAt);
        factBox.Field(t => t.Breached);
        factBox.Field(t => t.AgentName);
    }
}

/// <summary>Un FactBox sobre otra tabla (la cuenta del CRM con sus campos de soporte), enlazado por el número de cuenta.</summary>
[Page, Caption("Customer")]
public class TicketAccountFactBox : FactBoxPage<Account>
{
    protected override void Build(FactBoxBuilder<Account> factBox)
    {
        factBox.Field(a => a.Name);
        factBox.Field(a => a.Type);
        factBox.Field(a => a.Phone).Control(FieldControl.Phone);
        factBox.Field(a => a.OpenPipeline).Format("N0");
    }
}

[Page(DelayedInsert = true), Caption("Conversation")]
public class TicketMessagesPart : ListPartPage<TicketMessage>
{
    protected override void Build(ListBuilder<TicketMessage> list)
    {
        list.Column(m => m.EntryNo).Width(80);
        list.Column(m => m.FromAgent).Width(110);
        list.Column(m => m.Internal).Width(110);
        list.Column(m => m.Author).Width(140);
        list.Column(m => m.Body);
        list.OrderBy(m => m.EntryNo);
        list.Paging(PagingMode.Pages, 20);
    }
}

// ---- Configuración ----

[Page(UsageCategory.Administration, DelayedInsert = true), Caption("SLA Policies")]
public class SlaPolicyList : ListPage<SlaPolicy>
{
    protected override void Build(ListBuilder<SlaPolicy> list)
    {
        list.Column(p => p.Tier).Width(160);
        list.Column(p => p.Priority).Width(160);
        list.Column(p => p.FirstResponseHours).Control(FieldControl.Stepper).Range(1, 720);
        list.Column(p => p.ResolutionHours).Control(FieldControl.Stepper).Range(1, 2160);
        list.OrderBy(p => p.Tier);
    }
}

[Page(UsageCategory.Administration), Caption("Agents")]
public class AgentList : ListPage<Agent>
{
    protected override void Build(ListBuilder<Agent> list)
    {
        list.Column(a => a.Photo).Control(FieldControl.Image).Width(70);
        list.Column(a => a.Code).Width(110);
        list.Column(a => a.Name);
        list.Column(a => a.Email).Control(FieldControl.Email);
        list.Column(a => a.UserCode).Width(130);
        list.Column(a => a.Team);
        list.Column(a => a.Active).Width(90);
        list.Column(a => a.OpenTickets).Width(130);
        list.CardPage<AgentCard>();
        list.OrderBy(a => a.Name);
    }
}

[Page, Caption("Agent Card")]
public class AgentCard : CardPage<Agent>
{
    protected override void Build(CardBuilder<Agent> card)
    {
        card.Group("General", g =>
        {
            g.Field(a => a.Code);
            g.Field(a => a.Name);
            g.Field(a => a.Email).Control(FieldControl.Email);
            g.Field(a => a.UserCode).Help("The platform user that works as this agent: «Assign to me» and «My tickets» use it.");
            g.Field(a => a.Team).Control(FieldControl.Radio);
            g.Field(a => a.Active).Control(FieldControl.Switch);
            g.Field(a => a.OpenTickets);
            g.Field(a => a.Photo).Control(FieldControl.Image);
        });
    }
}

// ---- La cuenta del CRM con lo del helpdesk (extensión de página) ----

[ExtendsPage(typeof(AccountCard))]
public class AccountCardSupport : PageExtension<Account>
{
    protected override void Build(PageExtensionBuilder<Account> page)
    {
        // Con anclas (25/11/2026): el grupo Support justo detrás de General y los tickets delante de los contactos.
        page.AddAfter("General", c => c.Group("Support", g =>
        {
            g.Field<AccountSupport>(s => s.SupportTier).Control(FieldControl.ToggleGroup);
            g.Field<AccountSupport>(s => s.SupportEmail).Control(FieldControl.Email);
            g.Field<AccountSupport>(s => s.SupportUntil);
            g.Field<AccountSupport>(s => s.SupportAgent);
            g.Field<AccountSupport>(s => s.SupportAgentEmail);
            g.Field<AccountSupport>(s => s.OpenTickets);
        }));
        page.AddBefore("AccountContactsPart", c => c.Part<AccountTicketsPart>().Caption("Tickets").Link<Ticket>(t => t.AccountNo, a => a.No));
    }

    [PageAction("New ticket", Icon = "life-buoy", Area = ActionArea.Process, Permission = "northwind_helpdesk.ticket:Insert")]
    public void NewTicket(Account account, ActionContext<Account> context) => context.Open<TicketCard>();
}

[ExtendsPage(typeof(AccountList))]
public class AccountListSupport : PageExtension<Account>
{
    protected override void Build(PageExtensionBuilder<Account> page)
    {
        page.AddColumn<AccountSupport>(s => s.SupportTier).After<Account>(a => a.Type).Control(FieldControl.Badge);
        page.AddColumn<AccountSupport>(s => s.OpenTickets).After<AccountSupport>(s => s.SupportTier);
        page.AddView("With open tickets", v => v.Where<AccountSupport>(s => s.OpenTickets, ">0"));
        page.AddFilterField<AccountSupport>(s => s.SupportUntil);
    }
}

[Page, Caption("Tickets")]
public class AccountTicketsPart : ListPartPage<Ticket>
{
    protected override void Build(ListBuilder<Ticket> list)
    {
        list.Column(t => t.No).Width(90);
        list.Column(t => t.Subject);
        list.Column(t => t.Priority).Control(FieldControl.Badge);
        list.Column(t => t.Status).Control(FieldControl.Badge);
        list.CardPage<TicketCard>();
        list.OrderBy(t => t.No, descending: true);
        list.Paging(PagingMode.Pages, 10);
    }
}

/// <summary>Lo que comparten las acciones de la lista y de la ficha.</summary>
internal static class TicketWork
{
    /// <summary>Asigna al agente del usuario que actúa (por su código de usuario; si ningún agente lo tiene, por el correo o el nombre).</summary>
    public static void Assign(IQueryable<Ticket> tickets, ActionContext<Ticket> context)
    {
        var code = context.User.UserCode;
        var me = context.User.DisplayName;
        var agent = (code is null ? null : context.Data.Query<Agent>().FirstOrDefault(a => a.Active && a.UserCode == code))
            ?? context.Data.Query<Agent>().FirstOrDefault(a => a.Active && a.UserCode == null && (a.Email == me || a.Name == me))
            ?? throw new PlatformException(T("There is no active agent for your user. Set your user code on an agent."));
        foreach (var ticket in tickets.ToList())
        {
            ticket.AgentCode = agent.Code;
            if (ticket.Status == TicketStatus.New) ticket.SetStatus(TicketStatus.Open, DateTimeOffset.UtcNow);
        }
        context.Message(T("Assigned to {0}.", agent.Name));
    }

    public static async Task ResolveAsync(IReadOnlyList<Ticket> tickets, ActionContext<Ticket> context, IEventPublisher events, TimeProvider clock)
    {
        foreach (var ticket in tickets.Where(t => t.IsOpen))
        {
            ticket.SetStatus(TicketStatus.Resolved, clock.GetUtcNow());
            await events.PublishAsync(new TicketResolved(ticket.No, ticket.AccountNo, ticket.Subject, context.User.DisplayName), context.CancellationToken);
        }
    }
}

/// <summary>
/// Formulario público de alta de tickets (punto 2, <c>PageAccess.Public</c>): se abre sin sesión en
/// <c>/{tenant}/{entorno}/public/open-a-ticket</c> con el rol Anonymous, que necesita el conjunto NW-HELPDESK-PUBLIC. El
/// número de cuenta se escribe como texto (el visitante no puede leer las cuentas) y lo comprueba la clave foránea.
/// </summary>
[Page(Access = PageAccess.Public), Caption("Open a ticket")]
public class PublicTicketForm : CardPage<Ticket>
{
    protected override void Build(CardBuilder<Ticket> card)
    {
        card.Group("Your request", g =>
        {
            g.Field(t => t.Subject).FullWidth().Placeholder("A short summary of the problem");
            g.Field(t => t.AccountNo).Help("Your customer number, as it appears on your invoices.");
            g.Field(t => t.Priority).Control(FieldControl.ToggleGroup);
            g.Field(t => t.Description).Control(FieldControl.Textarea).FullWidth().Placeholder("What happened, and how to reproduce it…");
        });
    }
}

/// <summary>Lo que el rol Anonymous necesita para el formulario público: insertar tickets y abrir esa página.</summary>
[PermissionSet("NW-HELPDESK-PUBLIC", "Northwind Helpdesk: public ticket form")]
public sealed class PublicTicketPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.Table<Ticket>(TablePermission.Insert).Page<PublicTicketForm>()
        // Para el SLA que calcula el suscriptor al abrir el ticket, nunca para leer desde la página.
        .Indirect<Account>(TablePermission.Read).Indirect<SlaPolicy>(TablePermission.Read);
}
