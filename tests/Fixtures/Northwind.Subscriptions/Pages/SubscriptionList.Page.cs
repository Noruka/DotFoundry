using DotFoundry.Events;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Subscriptions;

[Page(UsageCategory.Lists), Caption("Subscriptions")]
public class SubscriptionList : ListPage<Subscription>
{
    protected override void Build(ListBuilder<Subscription> list)
    {
        list.Column(s => s.No).Width(90);
        list.Column(s => s.AccountName);
        list.Column(s => s.PlanName);
        list.Column(s => s.Status).Control(FieldControl.Badge).Width(120);
        list.Column(s => s.Seats).Width(90);
        list.Column(s => s.Mrr).Format("N2");
        list.Column(s => s.NextBillingDate);
        list.Column(s => s.Outstanding).Format("N2").Style<Subscription>(s => s.Outstanding > 0 ? FieldStyle.Attention : FieldStyle.Standard);
        list.FilterField(s => s.AutoRenew);
        list.FilterField(s => s.TrialEndsOn);
        list.CardPage<SubscriptionCard>();
        list.OrderBy(s => s.No, descending: true);
        list.FactBox<SubscriptionBillingFactBox>();
    }

    [PageAction("Activate", Icon = Icon.Zap, Promoted = true, Permission = "Modify")]
    public async Task Activate(IQueryable<Subscription> selected, ActionContext<Subscription> context, IBillingEngine billing, IEventPublisher events)
    {
        foreach (var subscription in selected.Where(s => s.Status == SubscriptionStatus.Trial).ToList())
        {
            subscription.Status = SubscriptionStatus.Active;
            subscription.NextBillingDate = DateOnly.FromDateTime(DateTime.UtcNow);
            billing.Reprice(subscription, context.Data.Query<Plan>().First(p => p.Code == subscription.PlanCode));
            await events.PublishAsync(new SubscriptionActivated(subscription.No, subscription.AccountNo, subscription.Mrr), context.CancellationToken);
        }
    }

    [PageAction("Cancel at period end", Icon = Icon.CalendarOff, Group = "Renewal", Confirm = "Stop renewing {count} subscription(s)?", Permission = "Modify")]
    public void CancelAtPeriodEnd(IQueryable<Subscription> selected)
    {
        foreach (var subscription in selected) subscription.AutoRenew = false;
    }

    /// <summary>Runs billing now as a job (the same one that runs nightly) in the session's company.</summary>
    [PageAction("Run billing now", Icon = Icon.Play, Area = ActionArea.Process, Confirm = "Bill every subscription due today?", Permission = "northwind_subscriptions.subscription_invoice:Insert")]
    public async Task RunBilling(ActionContext<Subscription> context, DotFoundry.Jobs.IJobScheduler jobs)
    {
        await jobs.EnqueueAsync<BillingRunJob>(cancellationToken: context.CancellationToken);
        context.Message(T("Billing run queued. Refresh in a moment to see the new invoices."));
    }

    [PageAction("MRR", Icon = Icon.TrendingUp, Area = ActionArea.Reports)]
    public void Mrr(ActionContext<Subscription> context)
    {
        var subscriptions = context.Data.Query<Subscription>();
        var mrr = subscriptions.Sum(s => (decimal?)s.Mrr) ?? 0;
        var paying = subscriptions.Count(s => s.Mrr > 0);
        context.Message(T("MRR {0:N2} from {1} paying subscription(s); ARR {2:N2}.", mrr, paying, mrr * 12));
    }
}
