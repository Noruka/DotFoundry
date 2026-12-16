using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

[Caption("New tickets")]
public class NewTicketsCue : CueWidget<Ticket>
{
    protected override void Build(CueBuilder<Ticket> cue) => cue
        .Where(t => t.Status, FilterOperator.Equals, TicketStatus.New).Icon(Icon.Inbox).Description("Waiting for an agent").OpensPage<TicketList>();
}
