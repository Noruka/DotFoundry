using DotFoundry.Events;
using DotFoundry.Jobs;

namespace Northwind.Subscriptions;

/// <summary>
/// Daily billing: ending trials become active, every subscription with an elapsed period gets its invoice, and invoices
/// unpaid for more than 15 days set the subscription to "Past due".
/// </summary>
[Job("billing-run", Caption = "Subscription billing run", Cron = "0 1 * * *")]
public sealed class BillingRunJob(IBillingEngine billing, IEventPublisher events, TimeProvider clock) : IJob
{
    public async Task RunAsync(JobContext context)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var plans = context.Data.Query<Plan>().ToDictionary(p => p.Code);

        foreach (var trial in context.Data.Query<Subscription>().Where(s => s.Status == SubscriptionStatus.Trial && s.TrialEndsOn <= today).ToList())
        {
            trial.Status = SubscriptionStatus.Active;
            billing.Reprice(trial, plans[trial.PlanCode]);
            await events.PublishAsync(new SubscriptionActivated(trial.No, trial.AccountNo, trial.Mrr), context.CancellationToken);
        }
        // Queries see pending changes, so just-activated subscriptions are billed without an explicit save.
        foreach (var subscription in context.Data.Query<Subscription>().Where(s => s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.PastDue).ToList())
        {
            // One period per run and subscription: if the job was stopped, it catches up over the following runs.
            if (!subscription.AutoRenew && subscription.NextBillingDate <= today)
            {
                subscription.Status = SubscriptionStatus.Cancelled;
                subscription.CancelledOn = today;
                billing.Reprice(subscription, plans[subscription.PlanCode]);
                continue;
            }
            billing.BillPeriod(context.Data, subscription, plans[subscription.PlanCode], today);
        }

        var overdue = context.Data.Query<SubscriptionInvoice>().Where(i => i.Status == InvoiceStatus.Issued && i.DueDate < today).Select(i => i.SubscriptionNo).Distinct().ToList();
        foreach (var subscription in context.Data.Query<Subscription>().Where(s => overdue.Contains(s.No) && s.Status == SubscriptionStatus.Active))
            subscription.Status = SubscriptionStatus.PastDue;
    }
}
