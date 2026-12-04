using DotFoundry.Tables;

namespace Northwind.Subscriptions;

public sealed class BillingEngine : IBillingEngine
{
    public void Reprice(Subscription subscription, Plan plan)
    {
        var extraSeats = Math.Max(0, subscription.Seats - plan.IncludedSeats);
        var monthly = plan.BasePrice + extraSeats * plan.PricePerSeat;
        var months = Months(plan.Interval);
        var period = monthly * months * (plan.Interval == BillingInterval.Yearly ? 0.85m : 1m);   // yearly billing is 15% cheaper
        period *= 1 - subscription.DiscountPct / 100m;
        subscription.PeriodPrice = Math.Round(period, 2);
        subscription.Mrr = subscription.Status is SubscriptionStatus.Active or SubscriptionStatus.PastDue ? Math.Round(subscription.PeriodPrice / months, 2) : 0;
    }

    public DateOnly NextPeriod(DateOnly from, BillingInterval interval) => from.AddMonths(Months(interval));

    public SubscriptionInvoice? BillPeriod(IDataContext data, Subscription subscription, Plan plan, DateOnly today)
    {
        if (subscription.Status is not (SubscriptionStatus.Active or SubscriptionStatus.PastDue)) return null;
        var start = subscription.NextBillingDate ?? subscription.StartDate;
        if (start > today) return null;
        var end = NextPeriod(start, plan.Interval).AddDays(-1);

        // Usage above the included amount: the period's unbilled API calls.
        var usage = data.Query<UsageRecord>().Where(u => u.SubscriptionNo == subscription.No && !u.Billed && u.Date <= end).ToList();
        var calls = usage.Where(u => u.Metric == UsageMetric.ApiCalls).Sum(u => u.Quantity);
        var overage = Math.Max(0, calls - plan.ApiCallsIncluded * Months(plan.Interval));
        var usageAmount = Math.Round(overage / 1000m * plan.PricePer1000Calls, 2);
        foreach (var record in usage) record.Billed = true;

        Reprice(subscription, plan);
        var invoice = new SubscriptionInvoice
        {
            SubscriptionNo = subscription.No,
            AccountNo = subscription.AccountNo,
            Date = today,
            PeriodStart = start,
            PeriodEnd = end,
            SubscriptionAmount = subscription.PeriodPrice,
            UsageAmount = usageAmount,
            Amount = subscription.PeriodPrice + usageAmount,
            DueDate = today.AddDays(15),
        };
        data.Add(invoice);
        subscription.NextBillingDate = end.AddDays(1);
        return invoice;
    }

    public Subscription StartTrial(IDataContext data, string accountNo, Plan plan, DateOnly today)
    {
        var subscription = new Subscription
        {
            AccountNo = accountNo,
            PlanCode = plan.Code,
            Status = plan.TrialDays > 0 ? SubscriptionStatus.Trial : SubscriptionStatus.Active,
            StartDate = today,
            TrialEndsOn = plan.TrialDays > 0 ? today.AddDays(plan.TrialDays) : null,
            NextBillingDate = today.AddDays(plan.TrialDays),
        };
        Reprice(subscription, plan);
        data.Add(subscription);
        return subscription;
    }

    private static int Months(BillingInterval interval) => interval switch
    {
        BillingInterval.Quarterly => 3,
        BillingInterval.Yearly => 12,
        _ => 1,
    };
}
