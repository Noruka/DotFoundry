using DotFoundry.Tables;

namespace Northwind.Subscriptions;

/// <summary>
/// The billing engine as an extension service: period price, MRR, next date and a period's invoice with its usage. Used
/// by the card (when plan or seats change), the actions and the job.
/// </summary>
public interface IBillingEngine
{
    void Reprice(Subscription subscription, Plan plan);
    DateOnly NextPeriod(DateOnly from, BillingInterval interval);
    SubscriptionInvoice? BillPeriod(IDataContext data, Subscription subscription, Plan plan, DateOnly today);
    Subscription StartTrial(IDataContext data, string accountNo, Plan plan, DateOnly today);
}
