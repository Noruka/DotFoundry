using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Subscriptions;

[Page, Caption("Subscription")]
public class SubscriptionCard : CardPage<Subscription>
{
    protected override void Build(CardBuilder<Subscription> card)
    {
        card.Layout(CardLayout.FastTabs);
        card.Group("Subscription", g =>
        {
            g.Field(s => s.No);
            g.Field(s => s.AccountNo).Importance(Importance.Promoted);
            g.Field(s => s.PlanCode).Importance(Importance.Promoted);
            g.Field(s => s.Status).Control(FieldControl.Select).Importance(Importance.Promoted);
            g.Field(s => s.Seats).Control(FieldControl.Stepper).Range(1, 10_000);
            g.Field(s => s.DiscountPct).Control(FieldControl.Slider).Range(0, 50, 1);
            g.Field(s => s.AutoRenew).Control(FieldControl.Switch);
        });
        card.Group("Dates", g =>
        {
            g.Field(s => s.StartDate);
            g.Field(s => s.TrialEndsOn);
            g.Field(s => s.NextBillingDate);
            g.Field(s => s.CancelledOn).ReadOnly();
        });
        card.Group("Billing", g =>
        {
            g.Field(s => s.PeriodPrice).Format("N2").ReadOnly();
            g.Field(s => s.Mrr).Format("N2").ReadOnly().Importance(Importance.Promoted);
            g.Field(s => s.Invoiced).Format("N2");
            g.Field(s => s.Outstanding).Format("N2");
            g.Field(s => s.UnbilledUsage).Format("N0");
        });
        card.Part<SubscriptionUsagePart>().Caption("Usage").Link<UsageRecord>(u => u.SubscriptionNo, s => s.No);
        card.Part<SubscriptionInvoicesPart>().Caption("Invoices").Link<SubscriptionInvoice>(i => i.SubscriptionNo, s => s.No);
        card.FactBox<SubscriptionBillingFactBox>();
    }

    [PageAction("Bill now", Icon = Icon.Receipt, Promoted = true, Permission = "northwind_subscriptions.subscription_invoice:Insert")]
    public void BillNow(Subscription subscription, ActionContext<Subscription> context, IBillingEngine billing, TimeProvider clock)
    {
        var plan = context.Data.Query<Plan>().First(p => p.Code == subscription.PlanCode);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var invoice = billing.BillPeriod(context.Data, subscription, plan, today)
            ?? throw new PlatformException(subscription.NextBillingDate > today
                ? T("Nothing to bill until {0:d}.", subscription.NextBillingDate)
                : T("Only active subscriptions are billed."));
        context.Message(T("Invoice for {0:d}–{1:d}: {2:N2}.", invoice.PeriodStart, invoice.PeriodEnd, invoice.Amount));
    }
}
