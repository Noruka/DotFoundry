using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>The query's list: read-only, with totals and drill-down to the customer's invoices.</summary>
[Page(UsageCategory.ReportsAndAnalysis), Caption("Customer Sales")]
public class CustomerSalesList : ListPage<CustomerSalesRow>
{
    protected override void Build(ListBuilder<CustomerSalesRow> list)
    {
        list.Column(r => r.CustomerNo).Width(140);
        list.Column(r => r.CustomerName);
        list.Column(r => r.Year).Width(100);
        list.Column(r => r.Invoices).Width(110).Total();
        list.Column(r => r.Amount).Width(140).Total();
        list.DrillDown<SalesInvoiceList, SalesInvoice>().Link(i => i.CustomerNo, r => r.CustomerNo);
    }
}
