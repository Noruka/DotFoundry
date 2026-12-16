using DotFoundry.Pages;
using DotFoundry.Reports;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Subscriptions;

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

    [PageAction("Mark as paid", Icon = Icon.Banknote, Promoted = true, Permission = "Modify")]
    public void MarkPaid(IQueryable<SubscriptionInvoice> selected, ActionContext<SubscriptionInvoice> context)
    {
        var subscriptions = new HashSet<int>();
        foreach (var invoice in selected.Where(i => i.Status == InvoiceStatus.Issued))
        {
            invoice.Status = InvoiceStatus.Paid;
            subscriptions.Add(invoice.SubscriptionNo);
        }
        // A "Past due" subscription with no other unpaid invoices is current again.
        foreach (var subscription in context.Data.Query<Subscription>().Where(s => subscriptions.Contains(s.No) && s.Status == SubscriptionStatus.PastDue).ToList())
            if (!context.Data.Query<SubscriptionInvoice>().Any(i => i.SubscriptionNo == subscription.No && i.Status == InvoiceStatus.Issued))
                subscription.Status = SubscriptionStatus.Active;
    }

    [PageAction("Void", Icon = Icon.Ban, Confirm = "Void {count} invoice(s)?", Destructive = true, Permission = "Modify")]
    public void Void(IQueryable<SubscriptionInvoice> selected)
    {
        foreach (var invoice in selected)
        {
            if (invoice.Status == InvoiceStatus.Paid) throw new PlatformException(T("Invoice {0} is paid; it cannot be voided.", invoice.No));
            invoice.Status = InvoiceStatus.Void;
        }
    }
}
