using Northwind.Crm;
using DotFoundry.Events;
using DotFoundry.Pages;
using DotFoundry.Reports;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Subscriptions;

[Page(UsageCategory.Lists), Caption("Plans")]
public class PlanList : ListPage<Plan>
{
    protected override void Build(ListBuilder<Plan> list)
    {
        list.Column(p => p.Code).Width(130);
        list.Column(p => p.Name);
        list.Column(p => p.Interval).Width(130);
        list.Column(p => p.BasePrice).Format("N2");
        list.Column(p => p.IncludedSeats).Width(140);
        list.Column(p => p.PricePerSeat).Format("N2");
        list.Column(p => p.Features);
        list.Column(p => p.Active).Width(90);
        list.CardPage<PlanCard>();
        list.OrderBy(p => p.BasePrice);
    }
}

[Page, Caption("Plan Card")]
public class PlanCard : CardPage<Plan>
{
    protected override void Build(CardBuilder<Plan> card)
    {
        card.Group("Plan", g =>
        {
            g.Description("Plans are shared by every company of the environment.");
            g.Field(p => p.Code);
            g.Field(p => p.Name);
            g.Field(p => p.Interval).Control(FieldControl.ToggleGroup);
            g.Field(p => p.TrialDays).Control(FieldControl.Stepper).Range(0, 90);
            g.Field(p => p.Active).Control(FieldControl.Switch);
            g.Field(p => p.Features).FullWidth();
        });
        card.Group("Pricing (per month)", g =>
        {
            g.Field(p => p.BasePrice).Control(FieldControl.Currency);
            g.Field(p => p.IncludedSeats).Control(FieldControl.Stepper).Range(1, 10_000);
            g.Field(p => p.PricePerSeat).Control(FieldControl.Currency).Help("For every seat above the included ones.");
            g.Field(p => p.ApiCallsIncluded).Control(FieldControl.Number);
            g.Field(p => p.PricePer1000Calls).Control(FieldControl.Currency);
        });
        card.Group("Description", g =>
        {
            g.Columns(1);
            g.Field(p => p.Description).Control(FieldControl.Markdown);
        });
    }
}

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

    [PageAction("Activate", Icon = "zap", Promoted = true, Permission = "Modify")]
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

    [PageAction("Cancel at period end", Icon = "calendar-off", Group = "Renewal", Confirm = "Stop renewing {count} subscription(s)?", Permission = "Modify")]
    public void CancelAtPeriodEnd(IQueryable<Subscription> selected)
    {
        foreach (var subscription in selected) subscription.AutoRenew = false;
    }

    /// <summary>Lanza la facturación ahora en un job (el mismo que corre cada noche), en la empresa de la sesión.</summary>
    [PageAction("Run billing now", Icon = "play", Area = ActionArea.Process, Confirm = "Bill every subscription due today?", Permission = "northwind_subscriptions.subscription_invoice:Insert")]
    public async Task RunBilling(ActionContext<Subscription> context, DotFoundry.Jobs.IJobScheduler jobs)
    {
        await jobs.EnqueueAsync<BillingRunJob>(cancellationToken: context.CancellationToken);
        context.Message(T("Billing run queued. Refresh in a moment to see the new invoices."));
    }

    [PageAction("MRR", Icon = "trending-up", Area = ActionArea.Reports)]
    public void Mrr(ActionContext<Subscription> context)
    {
        var subscriptions = context.Data.Query<Subscription>();
        var mrr = subscriptions.Sum(s => (decimal?)s.Mrr) ?? 0;
        var paying = subscriptions.Count(s => s.Mrr > 0);
        context.Message(T("MRR {0:N2} from {1} paying subscription(s); ARR {2:N2}.", mrr, paying, mrr * 12));
    }
}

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

    [PageAction("Bill now", Icon = "receipt", Promoted = true, Permission = "northwind_subscriptions.subscription_invoice:Insert")]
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

[Page(DelayedInsert = true), Caption("Usage")]
public class SubscriptionUsagePart : ListPartPage<UsageRecord>
{
    protected override void Build(ListBuilder<UsageRecord> list)
    {
        list.Column(u => u.Date).Width(140);
        list.Column(u => u.Metric).Width(160);
        list.Column(u => u.Quantity).Format("N0");
        list.Column(u => u.Billed).Width(90).ReadOnly();
        list.OrderBy(u => u.Date, descending: true);
        list.Paging(PagingMode.Pages, 10);
    }
}

[Page, Caption("Invoices")]
public class SubscriptionInvoicesPart : ListPartPage<SubscriptionInvoice>
{
    protected override void Build(ListBuilder<SubscriptionInvoice> list)
    {
        list.Column(i => i.No).Width(90);
        list.Column(i => i.Date).Width(130);
        list.Column(i => i.PeriodStart);
        list.Column(i => i.PeriodEnd);
        list.Column(i => i.Amount).Format("N2");
        list.Column(i => i.Status).Control(FieldControl.Badge);
        list.CardPage<SubscriptionInvoiceCard>();
        list.OrderBy(i => i.No, descending: true);
        list.Paging(PagingMode.Pages, 10);
    }
}

[Page(UsageCategory.History), Caption("Subscription Invoices")]
[PageReport(typeof(SubscriptionInvoiceReport), Promoted = true, Caption = "Print")]
public class SubscriptionInvoiceList : ListPage<SubscriptionInvoice>
{
    protected override void Build(ListBuilder<SubscriptionInvoice> list)
    {
        list.Column(i => i.No).Width(90);
        list.Column(i => i.Date).Width(130);
        list.Column(i => i.AccountName);
        list.Column(i => i.PeriodStart);
        list.Column(i => i.PeriodEnd);
        list.Column(i => i.SubscriptionAmount).Format("N2");
        list.Column(i => i.UsageAmount).Format("N2");
        list.Column(i => i.Amount).Format("N2");
        list.Column(i => i.Status).Control(FieldControl.Badge);
        list.Column(i => i.DueDate).Style<SubscriptionInvoice>(i => i.Status == InvoiceStatus.Issued && i.DueDate < DateOnly.FromDateTime(DateTime.UtcNow) ? FieldStyle.Unfavorable : FieldStyle.Standard);
        list.CardPage<SubscriptionInvoiceCard>();
        list.OrderBy(i => i.No, descending: true);
    }

    [PageAction("Mark as paid", Icon = "banknote", Promoted = true, Permission = "Modify")]
    public void MarkPaid(IQueryable<SubscriptionInvoice> selected, ActionContext<SubscriptionInvoice> context)
    {
        var subscriptions = new HashSet<int>();
        foreach (var invoice in selected.Where(i => i.Status == InvoiceStatus.Issued))
        {
            invoice.Status = InvoiceStatus.Paid;
            subscriptions.Add(invoice.SubscriptionNo);
        }
        // Una suscripción «Past due» sin más facturas pendientes vuelve a estar al día.
        foreach (var subscription in context.Data.Query<Subscription>().Where(s => subscriptions.Contains(s.No) && s.Status == SubscriptionStatus.PastDue).ToList())
            if (!context.Data.Query<SubscriptionInvoice>().Any(i => i.SubscriptionNo == subscription.No && i.Status == InvoiceStatus.Issued))
                subscription.Status = SubscriptionStatus.Active;
    }

    [PageAction("Void", Icon = "ban", Confirm = "Void {count} invoice(s)?", Destructive = true, Permission = "Modify")]
    public void Void(IQueryable<SubscriptionInvoice> selected)
    {
        foreach (var invoice in selected)
        {
            if (invoice.Status == InvoiceStatus.Paid) throw new PlatformException(T("Invoice {0} is paid; it cannot be voided.", invoice.No));
            invoice.Status = InvoiceStatus.Void;
        }
    }
}

[Page, Caption("Subscription Invoice")]
[PageReport(typeof(SubscriptionInvoiceReport), Promoted = true, Caption = "Print")]
public class SubscriptionInvoiceCard : CardPage<SubscriptionInvoice>
{
    protected override void Build(CardBuilder<SubscriptionInvoice> card)
    {
        card.Group("Invoice", g =>
        {
            g.Field(i => i.No);
            g.Field(i => i.Date).ReadOnly();
            g.Field(i => i.SubscriptionNo).ReadOnly();
            g.Field(i => i.AccountNo).ReadOnly();
            g.Field(i => i.Status).Control(FieldControl.Badge);
            g.Field(i => i.DueDate);
            g.Field(i => i.PaidOn).ReadOnly();
        });
        card.Group("Amounts", g =>
        {
            g.Field(i => i.PeriodStart).ReadOnly();
            g.Field(i => i.PeriodEnd).ReadOnly();
            g.Field(i => i.SubscriptionAmount).Format("N2").ReadOnly();
            g.Field(i => i.UsageAmount).Format("N2").ReadOnly();
            g.Field(i => i.Amount).Format("N2").ReadOnly();
        });
    }
}

// ---- La cuenta del CRM con sus suscripciones (extensión de página) ----

[ExtendsPage(typeof(AccountCard))]
public class AccountCardSubscriptions : PageExtension<Account>
{
    protected override void Build(PageExtensionBuilder<Account> page)
        => page.AddPart<AccountSubscriptionsPart>().Caption("Subscriptions").Link<Subscription>(s => s.AccountNo, a => a.No);

    [PageAction("Start trial", Icon = "sparkles", Area = ActionArea.Process, Permission = "northwind_subscriptions.subscription:Insert")]
    public void StartTrial(Account account, ActionContext<Account> context, IBillingEngine billing, TimeProvider clock)
    {
        var plan = context.Data.Query<Plan>().Where(p => p.Active).OrderBy(p => p.BasePrice).FirstOrDefault()
            ?? throw new PlatformException(T("There are no active plans."));
        var subscription = billing.StartTrial(context.Data, account.No, plan, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
        context.Message(T("{0} trial started for {1} until {2:d}.", plan.Name, account.Name, subscription.TrialEndsOn));
    }
}

[Page, Caption("Subscriptions")]
public class AccountSubscriptionsPart : ListPartPage<Subscription>
{
    protected override void Build(ListBuilder<Subscription> list)
    {
        list.Column(s => s.No).Width(90);
        list.Column(s => s.PlanName);
        list.Column(s => s.Status).Control(FieldControl.Badge);
        list.Column(s => s.Seats);
        list.Column(s => s.Mrr).Format("N2");
        list.CardPage<SubscriptionCard>();
        list.OrderBy(s => s.No, descending: true);
        list.Paging(PagingMode.Pages, 10);
    }
}

// ---- Permisos ----

[PermissionSet("NW-BILLING", "Northwind Subscriptions: billing")]
public sealed class BillingPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions
        .AllTables(TablePermission.All).AllPages().AllReports()
        .Table<Account>(TablePermission.Read).Page<AccountList>().Page<AccountCard>();
}

[PermissionSet("NW-PLANS-READ", "Northwind Subscriptions: plan catalogue (read)")]
public sealed class PlanReadPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.Table<Plan>(TablePermission.Read).Page<PlanList>().Page<PlanCard>();
}

// ---- Role Center de facturación ----

[Caption("MRR")]
public class MrrCue : CueWidget<Subscription>
{
    protected override void Build(CueBuilder<Subscription> cue) => cue
        .Sum(s => s.Mrr).Format("N2").Icon("trending-up").Description("Monthly recurring revenue").OpensPage<SubscriptionList>();
}

[Caption("Active subscriptions")]
public class ActiveSubscriptionsCue : CueWidget<Subscription>
{
    protected override void Build(CueBuilder<Subscription> cue) => cue
        .Where(s => s.Status, FilterOperator.Equals, SubscriptionStatus.Active).Icon("repeat").Description("Paying customers").OpensPage<SubscriptionList>();
}

[Caption("Trials")]
public class TrialsCue : CueWidget<Subscription>
{
    protected override void Build(CueBuilder<Subscription> cue) => cue
        .Where(s => s.Status, FilterOperator.Equals, SubscriptionStatus.Trial).Icon("sparkles").Description("Trying the product").OpensPage<SubscriptionList>();
}

[Caption("Past due")]
public class PastDueCue : CueWidget<Subscription>
{
    protected override void Build(CueBuilder<Subscription> cue) => cue
        .Where(s => s.Status, FilterOperator.Equals, SubscriptionStatus.PastDue).Icon("triangle-alert").Description("Unpaid invoices").OpensPage<SubscriptionList>();
}

[Caption("Outstanding invoices")]
public class OutstandingInvoicesCue : CueWidget<SubscriptionInvoice>
{
    protected override void Build(CueBuilder<SubscriptionInvoice> cue) => cue
        .Where(i => i.Status, FilterOperator.Equals, InvoiceStatus.Issued).Sum(i => i.Amount).Format("N2").Icon("receipt").Description("Issued, not paid").OpensPage<SubscriptionInvoiceList>();
}

[Caption("MRR by plan")]
public class MrrByPlanChart : ChartWidget<Subscription>
{
    protected override void Build(ChartBuilder<Subscription> chart) => chart.GroupBy(s => s.PlanCode).Sum(s => s.Mrr).Format("N0").Kind(ChartKind.Donut).Icon("chart-pie").OpensPage<SubscriptionList>();
}

[Caption("Upcoming renewals")]
public class UpcomingRenewalsList : ListWidget<Subscription>
{
    protected override void Build(ListWidgetBuilder<Subscription> list)
    {
        list.Where(s => s.Status, FilterOperator.NotEquals, SubscriptionStatus.Cancelled);
        list.Column(s => s.AccountName);
        list.Column(s => s.PlanName);
        list.Column(s => s.NextBillingDate);
        list.OrderBy(s => s.NextBillingDate).Take(8);
    }
}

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
