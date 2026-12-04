using Microsoft.Extensions.DependencyInjection;
using Northwind.Crm;
using DotFoundry.Events;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Subscriptions;

/// <summary>
/// El motor de facturación como servicio de la extensión: precio de un periodo, MRR, siguiente fecha y la factura de un
/// periodo con su consumo. Lo usan la ficha (al cambiar plan o puestos), las acciones y el job.
/// </summary>
public interface IBillingEngine
{
    void Reprice(Subscription subscription, Plan plan);
    DateOnly NextPeriod(DateOnly from, BillingInterval interval);
    SubscriptionInvoice? BillPeriod(IDataContext data, Subscription subscription, Plan plan, DateOnly today);
    Subscription StartTrial(IDataContext data, string accountNo, Plan plan, DateOnly today);
}

public sealed class BillingEngine : IBillingEngine
{
    public void Reprice(Subscription subscription, Plan plan)
    {
        var extraSeats = Math.Max(0, subscription.Seats - plan.IncludedSeats);
        var monthly = plan.BasePrice + extraSeats * plan.PricePerSeat;
        var months = Months(plan.Interval);
        var period = monthly * months * (plan.Interval == BillingInterval.Yearly ? 0.85m : 1m);   // el anual lleva un 15 % menos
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

        // Consumo por encima de lo incluido: las llamadas a la API sin facturar del periodo.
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

public sealed class SubscriptionsStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IBillingEngine, BillingEngine>();
}

/// <summary>Una suscripción que pasa a activa (fin de la prueba o alta directa); la escuchan quienes quieran.</summary>
public sealed record SubscriptionActivated(int SubscriptionNo, string AccountNo, decimal Mrr) : IIntegrationEvent;

public class SubscriptionEvents
{
    /// <summary>Al cambiar plan, puestos, descuento o estado en la ficha, se recalculan el precio y el MRR.</summary>
    [EventSubscriber(typeof(Subscription), TableEvent.OnBeforeModify)]
    [EventSubscriber(typeof(Subscription), TableEvent.OnBeforeInsert)]
    public void Reprice(Subscription subscription, IDataContext data, IBillingEngine billing)
    {
        var plan = data.Query<Plan>().FirstOrDefault(p => p.Code == subscription.PlanCode);
        if (plan is not null) billing.Reprice(subscription, plan);
    }

    /// <summary>Elegir un plan inactivo no se permite (se valida al aceptar el campo).</summary>
    [EventSubscriber(typeof(Subscription), TableEvent.OnAfterValidate, Field = nameof(Subscription.PlanCode))]
    public void PlanChosen(Subscription subscription, IDataContext data, IBillingEngine billing)
    {
        var plan = data.Query<Plan>().FirstOrDefault(p => p.Code == subscription.PlanCode);
        if (plan is { Active: false })
            throw new FieldValidationException(nameof(Subscription.PlanCode), T("The plan {0} is no longer sold.", plan.Name));
        if (plan is not null) billing.Reprice(subscription, plan);
    }

    /// <summary>
    /// Escucha un evento de integración de OTRA extensión: cuando el CRM gana una oportunidad y la cuenta no tiene
    /// suscripción, se le abre una prueba del plan activo más barato.
    /// </summary>
    [EventSubscriber]
    public void OnOpportunityWon(OpportunityWon won, IDataContext data, IBillingEngine billing, TimeProvider clock)
    {
        if (data.Query<Subscription>().Any(s => s.AccountNo == won.AccountNo && s.Status != SubscriptionStatus.Cancelled)) return;
        var plan = data.Query<Plan>().Where(p => p.Active).OrderBy(p => p.BasePrice).FirstOrDefault();
        if (plan is null) return;
        billing.StartTrial(data, won.AccountNo, plan, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
    }

    /// <summary>Una cuenta con suscripciones en vigor no se borra.</summary>
    [EventSubscriber(typeof(Account), TableEvent.OnBeforeDelete)]
    public void KeepSubscribedAccounts(Account account, IDataContext data)
    {
        if (data.Query<Subscription>().Any(s => s.AccountNo == account.No && s.Status != SubscriptionStatus.Cancelled))
            throw new PlatformException(T("{0} has active subscriptions; cancel them first.", account.Name));
    }
}

/// <summary>
/// La facturación diaria: pruebas que terminan pasan a activas, cada suscripción con el periodo vencido recibe su factura
/// y las facturas impagadas más de 15 días dejan la suscripción como «Past due».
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
        // Las consultas ven lo pendiente: las recién activadas entran en la facturación sin guardar a mano.
        foreach (var subscription in context.Data.Query<Subscription>().Where(s => s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.PastDue).ToList())
        {
            // Un periodo por ejecución y suscripción: si el job estuvo parado, se pone al día en las siguientes.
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

/// <summary>
/// Instalación: el catálogo de planes es común al entorno y se siembra una vez (<see cref="OnInstallAsync"/>); las
/// suscripciones de demostración, por empresa. La actualización recalcula el MRR de todas una sola vez.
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
