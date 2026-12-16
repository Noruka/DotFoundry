using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

[Caption("SLA breached")]
public class BreachedTicketsCue : CueWidget<Ticket>
{
    protected override void Build(CueBuilder<Ticket> cue) => cue
        .Where(t => t.Status, Ticket.OpenFilter).Where(t => t.Breached, FilterOperator.IsTrue)
        .Icon(Icon.Siren).Description("Past their due time").OpensPage<TicketList>();
}
