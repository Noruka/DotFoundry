using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

[Page(UsageCategory.Tasks, DelayedInsert = true), Caption("Timesheet")]
public class TimesheetList : ListPage<TimeEntry>
{
    protected override void Build(ListBuilder<TimeEntry> list)
    {
        list.Column(e => e.EntryNo).Width(90);
        list.Column(e => e.Date).Width(140);
        list.Column(e => e.ProjectCode).Width(180);
        list.Column(e => e.TaskNo).Width(200);
        list.Column(e => e.StartTime).Width(110);
        list.Column(e => e.Hours).Format("N2").Width(100);
        list.Column(e => e.Person);
        list.Column(e => e.Description);
        list.Column(e => e.Billable).Width(90);
        list.OrderBy(e => e.Date, descending: true);
    }
}
