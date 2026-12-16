using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

[Caption("Open tickets by priority")]
public class TicketsByPriorityChart : ChartWidget<Ticket>
{
    protected override void Build(ChartBuilder<Ticket> chart) => chart
        .Where(t => t.Status, Ticket.OpenFilter).GroupBy(t => t.Priority).Count().Kind(ChartKind.HorizontalBar).Icon(Icon.ChartBar).OpensPage<TicketList>();
}
