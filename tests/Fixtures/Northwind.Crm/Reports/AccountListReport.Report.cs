using DotFoundry.Pages;
using DotFoundry.Reports;
using DotFoundry.Tables;

namespace Northwind.Crm;

/// <summary>Account list with the default layout: a table in the PDF and a sheet in Excel, with nothing else declared.</summary>
[Report("account-list", UsageCategory.ReportsAndAnalysis), Caption("Account List")]
public class AccountListReport : ReportDefinition
{
    protected override void Dataset(DatasetBuilder<NoReportOptions> dataset) => dataset.Item<Account>()
        .RequestFilters(a => a.Type, a => a.Industry, a => a.Country)
        .Columns(a => a.No, a => a.Name, a => a.Type, a => a.Industry, a => a.City, a => a.Country, a => a.Employees)
        .OrderBy(a => a.Name);
}
