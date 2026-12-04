using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

[Page, Caption("Invoices")]
public class SubscriptionInvoicesPart : ListPartPage<SubscriptionInvoice>
{
    protected override void Build(ListBuilder<SubscriptionInvoice> list)
    {
        list.Column(i => i.No).Width(90);
        list.Column(i => i.Date).Width(130);
        list.Column(i => i.PeriodStart);
        list.Column(i => i.PeriodEnd);
        list.Column(i => i.Amount).Format("N2");
        list.Column(i => i.Status).Control(FieldControl.Badge);
        list.CardPage<SubscriptionInvoiceCard>();
        list.OrderBy(i => i.No, descending: true);
        list.Paging(PagingMode.Pages, 10);
    }
}
