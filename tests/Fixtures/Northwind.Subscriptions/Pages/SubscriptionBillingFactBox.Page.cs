using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

[Page, Caption("Billing")]
public class SubscriptionBillingFactBox : FactBoxPage<Subscription>
{
    protected override void Build(FactBoxBuilder<Subscription> factBox)
    {
        factBox.Field(s => s.Status);
        factBox.Field(s => s.PlanName);
        factBox.Field(s => s.PeriodPrice).Format("N2");
        factBox.Field(s => s.Mrr).Format("N2");
        factBox.Field(s => s.Invoiced).Format("N2");
        factBox.Field(s => s.Outstanding).Format("N2");
        factBox.Field(s => s.NextBillingDate);
    }
}
