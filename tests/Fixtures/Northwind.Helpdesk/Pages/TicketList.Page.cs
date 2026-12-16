using DotFoundry.Events;
using DotFoundry.Pages;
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

    [PageAction("Assign to me", Icon = Icon.UserCheck, Promoted = true, Permission = "Modify")]
    public void AssignToMe(IQueryable<Ticket> selected, ActionContext<Ticket> context)
        => TicketWork.Assign(selected, context);

    [PageAction("Escalate", Icon = Icon.CircleArrowUp, Group = "Triage", Permission = "Modify")]
    public void Escalate(IQueryable<Ticket> selected)
    {
        foreach (var ticket in selected.Where(t => !Ticket.Done.Contains(t.Status) && t.Priority < TicketPriority.Urgent))
            ticket.Priority++;
    }

    [PageAction("Resolve", Icon = Icon.CircleCheck, Group = "Triage", Confirm = "Resolve {count} ticket(s)?", Permission = "Modify")]
    public async Task Resolve(IQueryable<Ticket> selected, ActionContext<Ticket> context, IEventPublisher events, TimeProvider clock)
        => await TicketWork.ResolveAsync(selected.ToList(), context, events, clock);

    [PageAction("SLA report", Icon = Icon.Timer, Area = ActionArea.Reports)]
    public void SlaReport(ActionContext<Ticket> context)
    {
        var tickets = context.Data.Query<Ticket>();
        var resolved = tickets.Count(t => Ticket.Done.Contains(t.Status));
        var breached = tickets.Count(t => t.Breached);
        var rate = resolved == 0 ? 100 : Math.Round(100m * (resolved - tickets.Count(t => Ticket.Done.Contains(t.Status) && t.Breached)) / resolved, 1);
        context.Message(T("{0} open, {1} resolved, {2} breached; {3}% of the resolved met their SLA.", tickets.Count(t => !Ticket.Done.Contains(t.Status)), resolved, breached, rate));
    }

    [PageAction("SLA policies", Icon = Icon.TimerReset, Area = ActionArea.Related)]
    public void OpenPolicies(ActionContext<Ticket> context) => context.Open<SlaPolicyList>();
}
