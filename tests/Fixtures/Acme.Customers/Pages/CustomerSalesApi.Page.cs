using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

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
