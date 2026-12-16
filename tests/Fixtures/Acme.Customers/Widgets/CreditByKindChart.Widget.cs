using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

[Caption("Credit by kind")]
public class CreditByKindChart : ChartWidget<Customer>
{
    protected override void Build(ChartBuilder<Customer> chart) => chart
        .GroupBy(c => c.Kind)
        .Sum(c => c.CreditLimit)
        .Format("N0")
        .Kind(ChartKind.HorizontalBar)
        .Icon(Icon.ChartBar)
        .OpensPage<CustomerList>();
}
