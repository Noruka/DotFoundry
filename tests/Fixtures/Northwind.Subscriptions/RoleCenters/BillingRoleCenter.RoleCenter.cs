using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

[Profile("NW BILLING", Caption = "Billing manager"), Caption("Billing Manager")]
public class BillingRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter)
    {
        roleCenter.Widget<MrrCue>();
        roleCenter.Widget<ActiveSubscriptionsCue>();
        roleCenter.Widget<TrialsCue>();
        roleCenter.Widget<PastDueCue>();
        roleCenter.Widget<OutstandingInvoicesCue>().Size(4, 3);
        roleCenter.Widget<UpcomingRenewalsList>().Size(5, 8);
        roleCenter.Widget<MrrByPlanChart>().Size(3, 8);
    }
}
