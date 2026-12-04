using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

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
