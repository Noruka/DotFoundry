using DotFoundry.Pages;
using DotFoundry.Queries;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>The "sales by customer and year" row: one column per property, no PostgreSQL table.</summary>
[Caption("Customer Sales")]
public class CustomerSalesRow : QueryRow
{
    [Caption("Customer No.")] public string CustomerNo { get; set; } = string.Empty;
    [Caption("Customer Name")] public string CustomerName { get; set; } = string.Empty;
    [Caption("Year")] public int Year { get; set; }
    [Caption("Amount"), DecimalPlaces(2, 2)] public decimal Amount { get; set; }
    [Caption("Invoices")] public int Invoices { get; set; }

    /// <summary>Filter field: limits the invoices before summing (each customer's sales this year).</summary>
    [Caption("Posting Date Filter")] public DateOnly? PostingDateFilter { get; set; }
}

/// <summary>
/// Sales by customer and year: non-blocked customers with their invoices, grouped, in a single SQL query.
/// </summary>
[Query("customer_sales")]
public class CustomerSales : QueryDefinition<CustomerSalesRow>
{
    protected override void Build(QueryBuilder<CustomerSalesRow> q)
    {
        var customer = q.From<Customer>().Where(c => c.Blocked, "No");
        var invoice = customer.Join<SalesInvoice>(QueryJoin.Inner).On(i => i.CustomerNo, c => c.No);

        q.Group(r => r.CustomerNo, customer, c => c.No);
        q.Group(r => r.CustomerName, customer, c => c.Name);
        q.Group(r => r.Year, invoice, i => i.PostingDate, DatePart.Year);
        q.Sum(r => r.Amount, invoice, i => i.Amount);
        q.Count(r => r.Invoices, invoice);
        q.FilterField(r => r.PostingDateFilter, invoice, i => i.PostingDate);

        q.OrderBy(r => r.Year, descending: true).OrderBy(r => r.Amount, descending: true);
    }
}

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

/// <summary>Home page chart over the query: sales per year.</summary>
[Caption("Sales by year")]
public class SalesByYearChart : ChartWidget<CustomerSalesRow>
{
    protected override void Build(ChartBuilder<CustomerSalesRow> chart) => chart
        .GroupBy(r => r.Year)
        .Sum(r => r.Amount)
        .Format("N0")
        .Kind(ChartKind.Bar)
        .Icon("chart-column")
        .OpensPage<CustomerSalesList>();
}

/// <summary>The query through the API, read-only: <c>GET …/api/acme/sales/v1.0/customerSales</c>.</summary>
[Page, ApiPage(Publisher = "acme", Group = "sales", EntityName = "customerSale", EntitySetName = "customerSales"), Caption("Customer Sales API")]
public class CustomerSalesApi : ApiPage<CustomerSalesRow>
{
    protected override void Build(ApiBuilder<CustomerSalesRow> api)
    {
        api.Field(r => r.CustomerNo).Name("customerNumber");
        api.Field(r => r.CustomerName).Name("customerName");
        api.Field(r => r.Year).Name("year");
        api.Field(r => r.Amount).Name("amount");
        api.Field(r => r.Invoices).Name("invoices");
    }
}
