using DotFoundry.Pages;
using DotFoundry.Reports;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Subscriptions;

/// <summary>
/// Printable subscription invoice: one page per invoice with its header, the subscription it bills and the amounts.
/// Opened from the invoice list and card with the row (or the selection) as the filter.
/// </summary>
[Report("subscription-invoice", UsageCategory.Documents), Caption("Subscription Invoice")]
public class SubscriptionInvoiceReport : ReportDefinition
{
    protected override void Dataset(DatasetBuilder<NoReportOptions> dataset)
    {
        var invoices = dataset.Item<SubscriptionInvoice>()
            .RequestFilters(i => i.No, i => i.AccountNo, i => i.Date, i => i.Status)
            .OrderBy(i => i.No);
        invoices.Item<Subscription>((i, s) => s.No == i.SubscriptionNo)
            .Columns(s => s.No, s => s.PlanName, s => s.Seats, s => s.DiscountPct, s => s.PeriodPrice);
    }

    protected override void Pdf(PdfLayout<NoReportOptions> pdf) => pdf
        .Footer(f => f.Line().PageNumbers())
        .ForEach<SubscriptionInvoice>(invoice => invoice
            .Text(s => s.CompanyName ?? string.Empty, PdfTextStyle.Small)
            .Heading(i => T("Invoice {0}", i.No))
            .Fields(i => i.Date, i => i.DueDate, i => i.AccountNo, i => i.AccountName, i => i.PeriodStart, i => i.PeriodEnd, i => i.Status)
            .Spacer(6)
            .Table<Subscription>(t => t
                .Column(s => s.No, width: 25)
                .Column(s => s.PlanName)
                .Column(s => s.Seats, width: 20)
                .Column(s => s.DiscountPct, width: 25)
                .Column(s => s.PeriodPrice, width: 35)
                .WithoutTotals())
            .Spacer(4)
            .Line()
            .Fields(i => i.SubscriptionAmount, i => i.UsageAmount, i => i.Amount),
            newPagePerRow: true);
}
