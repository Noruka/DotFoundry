using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

[Caption("Hours this month")]
public class HoursThisMonthCue : CueWidget<TimeEntry>
{
    protected override void Build(CueBuilder<TimeEntry> cue) => cue
        .Where(e => e.Date, FilterOperator.DateIs, "ThisMonth").Sum(e => e.Hours).Format("N1").Icon(Icon.Clock).Description("Logged").OpensPage<TimesheetList>();
}
