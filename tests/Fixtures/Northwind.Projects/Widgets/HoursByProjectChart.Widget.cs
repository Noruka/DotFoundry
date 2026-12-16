using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

[Caption("Hours by project")]
public class HoursByProjectChart : ChartWidget<TimeEntry>
{
    protected override void Build(ChartBuilder<TimeEntry> chart) => chart
        .Where(e => e.Date, FilterOperator.InLast, 30, "Days").GroupBy(e => e.ProjectCode).Sum(e => e.Hours).Format("N1").Kind(ChartKind.Bar).Icon(Icon.ChartColumn);
}
