using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>Home page chart over the query: sales per year.</summary>
[Caption("Sales by year")]
public class SalesByYearChart : ChartWidget<CustomerSalesRow>
{
    protected override void Build(ChartBuilder<CustomerSalesRow> chart) => chart
        .GroupBy(r => r.Year)
        .Sum(r => r.Amount)
        .Format("N0")
        .Kind(ChartKind.Bar)
        .Icon(Icon.ChartColumn)
        .OpensPage<CustomerSalesList>();
}
