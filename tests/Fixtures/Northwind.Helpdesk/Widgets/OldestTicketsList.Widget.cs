using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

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
