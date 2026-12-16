using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Caption("Accounts by industry")]
public class AccountsByIndustryChart : ChartWidget<Account>
{
    protected override void Build(ChartBuilder<Account> chart) => chart.GroupBy(a => a.Industry).Count().Kind(ChartKind.Donut).Icon(Icon.ChartPie).OpensPage<AccountList>();
}
