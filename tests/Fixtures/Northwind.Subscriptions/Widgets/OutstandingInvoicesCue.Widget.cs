using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

[Caption("Outstanding invoices")]
public class OutstandingInvoicesCue : CueWidget<SubscriptionInvoice>
{
    protected override void Build(CueBuilder<SubscriptionInvoice> cue) => cue
        .Where(i => i.Status, FilterOperator.Equals, InvoiceStatus.Issued).Sum(i => i.Amount).Format("N2").Icon(Icon.Receipt).Description("Issued, not paid").OpensPage<SubscriptionInvoiceList>();
}
