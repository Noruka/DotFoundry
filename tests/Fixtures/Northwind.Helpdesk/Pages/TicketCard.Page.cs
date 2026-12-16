using Northwind.Crm;
using DotFoundry.Events;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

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
        card.Attachments();
    }

    [PageAction("Assign to me", Icon = Icon.UserCheck, Promoted = true, Permission = "Modify")]
    public void AssignToMe(Ticket ticket, ActionContext<Ticket> context) => TicketWork.Assign(new[] { ticket }.AsQueryable(), context);

    [PageAction("Resolve", Icon = Icon.CircleCheck, Promoted = true, Permission = "Modify")]
    public async Task Resolve(Ticket ticket, ActionContext<Ticket> context, IEventPublisher events, TimeProvider clock)
        => await TicketWork.ResolveAsync([ticket], context, events, clock);

    [PageAction("Reopen", Icon = Icon.RotateCcw, Permission = "Modify")]
    public void Reopen(Ticket ticket, TimeProvider clock) => ticket.SetStatus(TicketStatus.Open, clock.GetUtcNow());

    [PageAction("Account", Icon = Icon.Building2, Area = ActionArea.Related)]
    public void OpenAccount(Ticket ticket, ActionContext<Ticket> context)
    {
        var account = context.Data.Query<Account>().First(a => a.No == ticket.AccountNo);
        context.Open<AccountCard>(account);
    }
}
