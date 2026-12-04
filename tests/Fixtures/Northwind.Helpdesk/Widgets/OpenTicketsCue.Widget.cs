using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

[Caption("Open tickets")]
public class OpenTicketsCue : CueWidget<Ticket>
{
    protected override void Build(CueBuilder<Ticket> cue) => cue
        .Where(t => t.Status, Ticket.OpenFilter).Icon("life-buoy").Description("Not resolved yet").OpensPage<TicketList>();
}
