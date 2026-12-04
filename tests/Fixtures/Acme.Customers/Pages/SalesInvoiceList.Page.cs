using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

[Page(UsageCategory.Documents), Caption("Sales Invoices")]
public class SalesInvoiceList : ListPage<SalesInvoice>
{
    protected override void Build(ListBuilder<SalesInvoice> list)
    {
        list.Column(i => i.No).Width(120);
        list.Column(i => i.CustomerNo).Width(140);
        list.Column(i => i.CustomerName);        // FlowField (Lookup): sorted and filtered in SQL like any other
        list.Column(i => i.PostingDate);
        list.Column(i => i.Amount).Format("N2");
        list.Column(i => i.Open);
        list.CardPage<SalesInvoiceCard>();
        list.OrderBy(i => i.PostingDate, descending: true);
        list.Paging(PagingMode.Pages, 20);
    }
}
