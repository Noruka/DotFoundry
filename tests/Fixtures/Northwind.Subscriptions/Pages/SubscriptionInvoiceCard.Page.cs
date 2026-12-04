using DotFoundry.Pages;
using DotFoundry.Reports;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

[Page, Caption("Subscription Invoice")]
[PageReport(typeof(SubscriptionInvoiceReport), Promoted = true, Caption = "Print")]
public class SubscriptionInvoiceCard : CardPage<SubscriptionInvoice>
{
    protected override void Build(CardBuilder<SubscriptionInvoice> card)
    {
        card.Group("Invoice", g =>
        {
            g.Field(i => i.No);
            g.Field(i => i.Date).ReadOnly();
            g.Field(i => i.SubscriptionNo).ReadOnly();
            g.Field(i => i.AccountNo).ReadOnly();
            g.Field(i => i.Status).Control(FieldControl.Badge);
            g.Field(i => i.DueDate);
            g.Field(i => i.PaidOn).ReadOnly();
        });
        card.Group("Amounts", g =>
        {
            g.Field(i => i.PeriodStart).ReadOnly();
            g.Field(i => i.PeriodEnd).ReadOnly();
            g.Field(i => i.SubscriptionAmount).Format("N2").ReadOnly();
            g.Field(i => i.UsageAmount).Format("N2").ReadOnly();
            g.Field(i => i.Amount).Format("N2").ReadOnly();
        });
    }
}
