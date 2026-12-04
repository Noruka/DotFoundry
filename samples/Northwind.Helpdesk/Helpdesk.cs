using Northwind.Crm;
using DotFoundry.Events;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Pages;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Helpdesk;

// ---- Eventos ----

/// <summary>Lo publica quien resuelve un ticket; aquí lo escucha el propio helpdesk para dejar constancia en el CRM.</summary>
public sealed record TicketResolved(int TicketNo, string AccountNo, string Subject, string ResolvedBy) : IIntegrationEvent;

/// <summary>
/// Los suscriptores leen cuentas y políticas de SLA y escriben en tickets y actividades del CRM aunque quien abre el ticket
/// no pueda hacerlo directamente (un visitante del formulario público): lo declaran como permisos indirectos, y los conjuntos
/// que los conceden dicen <c>Indirect</c>.
/// </summary>
[IndirectPermission(typeof(Account), TablePermission.Read)]
[IndirectPermission(typeof(SlaPolicy), TablePermission.Read)]
[IndirectPermission(typeof(Ticket), TablePermission.Read | TablePermission.Modify)]
[IndirectPermission(typeof(Activity), TablePermission.Insert)]
public class TicketEvents
{
    /// <summary>Al abrir un ticket: fecha de apertura y vencimientos según el nivel de soporte de la cuenta y la prioridad.</summary>
    [EventSubscriber(typeof(Ticket), TableEvent.OnBeforeInsert)]
    public async Task ApplySla(Ticket ticket, IDataContext data, TimeProvider clock)
    {
        if (ticket.OpenedAt == default) ticket.OpenedAt = clock.GetUtcNow();
        await SlaCalculator.ApplyAsync(ticket, data);
    }

    /// <summary>Al cambiar la prioridad en la ficha, los vencimientos se recalculan (un <c>OnAfterValidate</c> por campo).</summary>
    [EventSubscriber(typeof(Ticket), TableEvent.OnAfterValidate, Field = nameof(Ticket.Priority))]
    public Task PriorityChanged(Ticket ticket, IDataContext data) => SlaCalculator.ApplyAsync(ticket, data);

    /// <summary>La primera respuesta de un agente al cliente cuenta para el SLA y pasa el ticket de «New» a «Open».</summary>
    [EventSubscriber(typeof(TicketMessage), TableEvent.OnAfterInsert)]
    public void FirstResponse(TicketMessage message, IDataContext data, TimeProvider clock)
    {
        if (!message.FromAgent || message.Internal) return;
        var ticket = data.Query<Ticket>().FirstOrDefault(t => t.No == message.TicketNo);
        if (ticket is null || ticket.FirstResponseAt is not null) return;
        ticket.FirstResponseAt = clock.GetUtcNow();
        if (ticket.Status == TicketStatus.New) ticket.SetStatus(TicketStatus.Open, clock.GetUtcNow());
    }

    /// <summary>Una cuenta del CRM con tickets abiertos no se borra (evento de tabla de otra extensión).</summary>
    [EventSubscriber(typeof(Account), TableEvent.OnBeforeDelete)]
    public void KeepAccountsWithOpenTickets(Account account, IDataContext data)
    {
        var open = data.Query<Ticket>().Count(t => t.AccountNo == account.No && !Ticket.Done.Contains(t.Status));
        if (open > 0)
            throw new PlatformException(T("{0} has {1} open ticket(s); resolve them before deleting the account.", account.Name, open));
    }

    /// <summary>Al resolver, una actividad en el CRM (escritura en una tabla de otra extensión, en la misma transacción).</summary>
    [EventSubscriber]
    public void LogResolution(TicketResolved resolved, IDataContext data)
        => data.Add(new Activity
        {
            AccountNo = resolved.AccountNo,
            Type = ActivityType.Note,
            Subject = $"Ticket #{resolved.TicketNo} resolved: {resolved.Subject}",
            Done = true,
            Owner = resolved.ResolvedBy,
        });
}

internal static class SlaCalculator
{
    public static async Task ApplyAsync(Ticket ticket, IDataContext data)
    {
        var account = data.Query<Account>().FirstOrDefault(a => a.No == ticket.AccountNo);
        var tier = SupportTier.Basic;
        if (account is not null)
        {
            await data.LoadExtensionsAsync(account);
            var support = account.Extension<AccountSupport>();
            if (support.SupportUntil is null || support.SupportUntil >= DateOnly.FromDateTime(ticket.OpenedAt.UtcDateTime))
                tier = support.SupportTier;
        }
        var policy = data.Query<SlaPolicy>().FirstOrDefault(p => p.Tier == tier && p.Priority == ticket.Priority);
        if (policy is null) return;
        var opened = ticket.OpenedAt == default ? DateTimeOffset.UtcNow : ticket.OpenedAt;
        ticket.FirstResponseDue = opened.AddHours(policy.FirstResponseHours);
        ticket.DueAt = opened.AddHours(policy.ResolutionHours);
    }
}

// ---- Job: vigilancia del SLA cada 15 minutos ----

[Job("sla-monitor", Caption = "Flag tickets past their SLA", Cron = "*/15 * * * *")]
public sealed class SlaMonitorJob(TimeProvider clock) : IJob
{
    public async Task RunAsync(JobContext context)
    {
        var now = clock.GetUtcNow();
        foreach (var ticket in context.Data.Query<Ticket>().Where(t => !Ticket.Done.Contains(t.Status) && !t.Breached && t.DueAt < now))
        {
            ticket.Breached = true;
            if (ticket.Priority < TicketPriority.Urgent) ticket.Priority++;   // escala al incumplir
        }
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }
}

// ---- Instalación y actualización ----

public sealed class HelpdeskLifecycle : ExtensionLifecycle
{
    public override async Task OnInstallPerCompanyAsync(LifecycleContext context)
    {
        if (!context.Data.Query<SlaPolicy>().Any())
            foreach (var policy in DefaultPolicies()) context.Data.Add(policy);
        if (!context.Data.Query<Agent>().Any())
        {
            context.Data.Add(new Agent { Code = "ADMIN", Name = "Administrator", Email = "admin@dotfoundry.local", UserCode = "ADMIN", Team = SupportTeam.SecondLine });
            context.Data.Add(new Agent { Code = "EVA", Name = "Eva Ruiz", Email = "eva@northwind.example" });
        }
        await context.Data.SaveChangesAsync(context.CancellationToken);

        // Tickets de demostración si el CRM sembró sus cuentas (el CRM se instala antes: es una dependencia).
        if (context.Data.Query<Ticket>().Any() || !context.Data.Query<Account>().Any(a => a.No == "NW-1010")) return;
        var premium = context.Data.Query<Account>().First(a => a.No == "NW-1010");
        await context.Data.LoadExtensionsAsync(premium, context.CancellationToken);
        premium.Extension<AccountSupport>().SupportTier = SupportTier.Premium;
        premium.Extension<AccountSupport>().SupportEmail = "support@northwind.example";
        premium.Extension<AccountSupport>().SupportAgent = "EVA";
        context.Data.Add(new Ticket { Subject = "Cannot export the monthly report", AccountNo = "NW-1010", Priority = TicketPriority.High, AgentCode = "EVA", Status = TicketStatus.Open, Categories = "reports" });
        context.Data.Add(new Ticket { Subject = "Question about invoices", AccountNo = "CT-2000", Channel = TicketChannel.Portal, Categories = "billing" });
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }

    /// <summary>La versión 1.0 no traía prioridad urgente en el nivel básico; la actualización la añade una sola vez.</summary>
    public override async Task OnUpgradePerCompanyAsync(UpgradeContext context)
    {
        const string tag = "NW-HELPDESK-URGENT-SLA-2026-10";
        if (await context.HasTagAsync(tag)) return;
        foreach (var policy in DefaultPolicies())
            if (!context.Data.Query<SlaPolicy>().Any(p => p.Tier == policy.Tier && p.Priority == policy.Priority))
                context.Data.Add(policy);
        await context.Data.SaveChangesAsync(context.CancellationToken);
        await context.SetTagAsync(tag);
    }

    /// <summary>La matriz por defecto: cuanto mejor el nivel y más alta la prioridad, menos horas.</summary>
    internal static IEnumerable<SlaPolicy> DefaultPolicies()
    {
        foreach (var tier in Enum.GetValues<SupportTier>())
            foreach (var priority in Enum.GetValues<TicketPriority>())
            {
                var factor = tier switch { SupportTier.Premium => 1, SupportTier.Business => 2, _ => 4 };
                var (response, resolution) = priority switch
                {
                    TicketPriority.Urgent => (1, 4),
                    TicketPriority.High => (2, 12),
                    TicketPriority.Normal => (4, 24),
                    _ => (8, 72),
                };
                yield return new SlaPolicy { Tier = tier, Priority = priority, FirstResponseHours = response * factor, ResolutionHours = resolution * factor };
            }
    }
}

// ---- Permisos ----

[PermissionSet("NW-HELPDESK-AGENT", "Northwind Helpdesk: agent")]
public sealed class HelpdeskAgentPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions
        .Table<Ticket>(TablePermission.Read | TablePermission.Insert | TablePermission.Modify)
        .Table<TicketMessage>(TablePermission.Read | TablePermission.Insert)
        .Table<SlaPolicy>(TablePermission.Read)
        .Table<Agent>(TablePermission.Read)
        .Table<AccountSupport>(TablePermission.Read)
        .Table<Account>(TablePermission.Read)
        .Table<Contact>(TablePermission.Read)
        .Table<Activity>(TablePermission.Read | TablePermission.Insert)
        .Page<TicketList>().Page<TicketCard>().Page<TicketMessagesPart>().Page<TicketSlaFactBox>().Page<TicketAccountFactBox>()
        .Page<AccountCard>().Page<AccountList>().Page<AgentList>();
}

[PermissionSet("NW-HELPDESK-ADMIN", "Northwind Helpdesk: administrator")]
public sealed class HelpdeskAdminPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.AllTables(TablePermission.All).AllPages();
}

// ---- Role Center del agente ----

[Caption("New tickets")]
public class NewTicketsCue : CueWidget<Ticket>
{
    protected override void Build(CueBuilder<Ticket> cue) => cue
        .Where(t => t.Status, FilterOperator.Equals, TicketStatus.New).Icon("inbox").Description("Waiting for an agent").OpensPage<TicketList>();
}

[Caption("Open tickets")]
public class OpenTicketsCue : CueWidget<Ticket>
{
    protected override void Build(CueBuilder<Ticket> cue) => cue
        .Where(t => t.Status, Ticket.OpenFilter).Icon("life-buoy").Description("Not resolved yet").OpensPage<TicketList>();
}

[Caption("SLA breached")]
public class BreachedTicketsCue : CueWidget<Ticket>
{
    protected override void Build(CueBuilder<Ticket> cue) => cue
        .Where(t => t.Status, Ticket.OpenFilter).Where(t => t.Breached, FilterOperator.IsTrue)
        .Icon("siren").Description("Past their due time").OpensPage<TicketList>();
}

[Caption("Resolved this week")]
public class ResolvedThisWeekCue : CueWidget<Ticket>
{
    protected override void Build(CueBuilder<Ticket> cue) => cue
        .Where(t => t.ResolvedAt, FilterOperator.DateIs, "ThisWeek").Icon("circle-check").Description("Good job").OpensPage<TicketList>();
}

[Caption("Open tickets by priority")]
public class TicketsByPriorityChart : ChartWidget<Ticket>
{
    protected override void Build(ChartBuilder<Ticket> chart) => chart
        .Where(t => t.Status, Ticket.OpenFilter).GroupBy(t => t.Priority).Count().Kind(ChartKind.HorizontalBar).Icon("chart-bar").OpensPage<TicketList>();
}

[Caption("Tickets by channel")]
public class TicketsByChannelChart : ChartWidget<Ticket>
{
    protected override void Build(ChartBuilder<Ticket> chart) => chart.GroupBy(t => t.Channel).Count().Kind(ChartKind.Pie).Icon("chart-pie").OpensPage<TicketList>();
}

[Caption("Oldest open tickets")]
public class OldestTicketsList : ListWidget<Ticket>
{
    protected override void Build(ListWidgetBuilder<Ticket> list)
    {
        list.Where(t => t.Status, Ticket.OpenFilter);
        list.Column(t => t.Subject);
        list.Column(t => t.AccountName);
        list.Column(t => t.Priority).Control(FieldControl.Badge);
        list.OrderBy(t => t.OpenedAt).Take(8);
    }
}

[Profile("NW SUPPORT", Caption = "Support agent"), Caption("Support Agent")]
public class SupportAgentRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter)
    {
        roleCenter.Widget<NewTicketsCue>();
        roleCenter.Widget<OpenTicketsCue>();
        roleCenter.Widget<BreachedTicketsCue>();
        roleCenter.Widget<ResolvedThisWeekCue>();
        roleCenter.Widget<OldestTicketsList>().Size(6, 8);
        roleCenter.Widget<TicketsByPriorityChart>().Size(3, 8);
        roleCenter.Widget<TicketsByChannelChart>().Size(3, 8);
    }
}
