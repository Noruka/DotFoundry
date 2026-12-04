using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

[Page(DelayedInsert = true), Caption("Conversation")]
public class TicketMessagesPart : ListPartPage<TicketMessage>
{
    protected override void Build(ListBuilder<TicketMessage> list)
    {
        list.Column(m => m.EntryNo).Width(80);
        list.Column(m => m.FromAgent).Width(110);
        list.Column(m => m.Internal).Width(110);
        list.Column(m => m.Author).Width(140);
        list.Column(m => m.Body);
        list.OrderBy(m => m.EntryNo);
        list.Paging(PagingMode.Pages, 20);
    }
}
