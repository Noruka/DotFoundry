using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

[Caption("Customers by kind")]
public class CustomersByKindChart : ChartWidget<Customer>
{
    protected override void Build(ChartBuilder<Customer> chart) => chart
        .GroupBy(c => c.Kind)
        .Count()
        .Kind(ChartKind.Donut)
        .Icon(Icon.ChartPie)
        .OpensPage<CustomerList>();
}
