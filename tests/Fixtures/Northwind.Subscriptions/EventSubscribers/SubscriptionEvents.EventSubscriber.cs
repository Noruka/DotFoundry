using Northwind.Crm;
using DotFoundry.Events;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Subscriptions;

public class SubscriptionEvents
{
    /// <summary>Changing plan, seats, discount or status on the card recalculates the price and the MRR.</summary>
    [EventSubscriber(typeof(Subscription), TableEvent.OnBeforeModify)]
    [EventSubscriber(typeof(Subscription), TableEvent.OnBeforeInsert)]
    public void Reprice(Subscription subscription, IDataContext data, IBillingEngine billing)
    {
        var plan = data.Query<Plan>().FirstOrDefault(p => p.Code == subscription.PlanCode);
        if (plan is not null) billing.Reprice(subscription, plan);
    }

    /// <summary>An inactive plan cannot be selected (validated when the field is accepted).</summary>
    [EventSubscriber(typeof(Subscription), TableEvent.OnAfterValidate, Field = nameof(Subscription.PlanCode))]
    public void PlanChosen(Subscription subscription, IDataContext data, IBillingEngine billing)
    {
        var plan = data.Query<Plan>().FirstOrDefault(p => p.Code == subscription.PlanCode);
        if (plan is { Active: false })
            throw new FieldValidationException(nameof(Subscription.PlanCode), T("The plan {0} is no longer sold.", plan.Name));
        if (plan is not null) billing.Reprice(subscription, plan);
    }

    /// <summary>
    /// Subscribes to an integration event from ANOTHER extension: when the CRM wins an opportunity and the account has no
    /// subscription, a trial of the cheapest active plan starts.
    /// </summary>
    [EventSubscriber]
    public void OnOpportunityWon(OpportunityWon won, IDataContext data, IBillingEngine billing, TimeProvider clock)
    {
        if (data.Query<Subscription>().Any(s => s.AccountNo == won.AccountNo && s.Status != SubscriptionStatus.Cancelled)) return;
        var plan = data.Query<Plan>().Where(p => p.Active).OrderBy(p => p.BasePrice).FirstOrDefault();
        if (plan is null) return;
        billing.StartTrial(data, won.AccountNo, plan, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
    }

    /// <summary>An account with active subscriptions cannot be deleted.</summary>
    [EventSubscriber(typeof(Account), TableEvent.OnBeforeDelete)]
    public void KeepSubscribedAccounts(Account account, IDataContext data)
    {
        if (data.Query<Subscription>().Any(s => s.AccountNo == account.No && s.Status != SubscriptionStatus.Cancelled))
            throw new PlatformException(T("{0} has active subscriptions; cancel them first.", account.Name));
    }
}
