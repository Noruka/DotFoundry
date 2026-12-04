using Northwind.Crm;
using DotFoundry.Extensions;

namespace Northwind.Subscriptions;

/// <summary>
/// Installation: the plan catalog is shared by the environment and seeded once (<see cref="OnInstallAsync"/>); demo
/// subscriptions are seeded per company. The upgrade recalculates the MRR of all subscriptions once.
/// </summary>
public sealed class SubscriptionsLifecycle : ExtensionLifecycle
{
    public override async Task OnInstallAsync(LifecycleContext context)
    {
        if (context.Data.Query<Plan>().Any()) return;
        context.Data.Add(new Plan { Code = "STARTER", Name = "Starter", BasePrice = 29, IncludedSeats = 3, PricePerSeat = 9, Features = PlanFeatures.Api, ApiCallsIncluded = 10_000, PricePer1000Calls = 0.5m, Description = "For **small teams** getting started." });
        context.Data.Add(new Plan { Code = "BUSINESS", Name = "Business", BasePrice = 99, IncludedSeats = 10, PricePerSeat = 8, Features = PlanFeatures.Api | PlanFeatures.Sso | PlanFeatures.AuditLog, ApiCallsIncluded = 100_000, PricePer1000Calls = 0.4m });
        context.Data.Add(new Plan { Code = "ENTERPRISE-Y", Name = "Enterprise (yearly)", Interval = BillingInterval.Yearly, BasePrice = 499, IncludedSeats = 50, PricePerSeat = 6, Features = PlanFeatures.Api | PlanFeatures.Sso | PlanFeatures.AuditLog | PlanFeatures.PrioritySupport | PlanFeatures.CustomDomain, TrialDays = 30, ApiCallsIncluded = 1_000_000, PricePer1000Calls = 0.2m });
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }

    public override async Task OnInstallPerCompanyAsync(LifecycleContext context)
    {
        if (context.Data.Query<Subscription>().Any() || !context.Data.Query<Account>().Any(a => a.No == "NW-1010")) return;
        var billing = new BillingEngine();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var business = context.Data.Query<Plan>().First(p => p.Code == "BUSINESS");
        var active = new Subscription { AccountNo = "NW-1010", PlanCode = "BUSINESS", Status = SubscriptionStatus.Active, Seats = 25, StartDate = today.AddMonths(-3), NextBillingDate = today };
        billing.Reprice(active, business);
        context.Data.Add(active);
        billing.StartTrial(context.Data, "CT-2000", context.Data.Query<Plan>().First(p => p.Code == "STARTER"), today.AddDays(-5));
        await context.Data.SaveChangesAsync(context.CancellationToken);
        context.Data.Add(new UsageRecord { SubscriptionNo = active.No, Date = today.AddDays(-2), Quantity = 140_000 });
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }

    public override async Task OnUpgradePerCompanyAsync(UpgradeContext context)
    {
        const string tag = "NW-SUBSCRIPTIONS-MRR-2026-10";
        if (await context.HasTagAsync(tag)) return;
        var billing = new BillingEngine();
        var plans = context.Data.Query<Plan>().ToDictionary(p => p.Code);
        foreach (var subscription in context.Data.Query<Subscription>().ToList())
            billing.Reprice(subscription, plans[subscription.PlanCode]);
        await context.Data.SaveChangesAsync(context.CancellationToken);
        await context.SetTagAsync(tag);
    }
}
