using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

[Caption("Tickets by channel")]
public class TicketsByChannelChart : ChartWidget<Ticket>
{
    protected override void Build(ChartBuilder<Ticket> chart) => chart.GroupBy(t => t.Channel).Count().Kind(ChartKind.Pie).Icon(Icon.ChartPie).OpensPage<TicketList>();
}
