using DotFoundry.Queries;

namespace Acme.Customers;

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
