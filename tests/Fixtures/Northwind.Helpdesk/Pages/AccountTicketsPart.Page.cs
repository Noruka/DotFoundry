using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

[Page, Caption("Tickets")]
public class AccountTicketsPart : ListPartPage<Ticket>
{
    protected override void Build(ListBuilder<Ticket> list)
    {
        list.Column(t => t.No).Width(90);
        list.Column(t => t.Subject);
        list.Column(t => t.Priority).Control(FieldControl.Badge);
        list.Column(t => t.Status).Control(FieldControl.Badge);
        list.CardPage<TicketCard>();
        list.OrderBy(t => t.No, descending: true);
        list.Paging(PagingMode.Pages, 10);
    }
}
