using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

[Caption("Tasks by state")]
public class TasksByStateChart : ChartWidget<ProjectTask>
{
    protected override void Build(ChartBuilder<ProjectTask> chart) => chart.GroupBy(t => t.State).Count().Kind(ChartKind.Donut).Icon(Icon.ChartPie).OpensPage<TaskList>();
}
