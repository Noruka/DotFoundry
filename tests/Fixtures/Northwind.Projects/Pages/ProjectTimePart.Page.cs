using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

[Page(DelayedInsert = true), Caption("Time")]
public class ProjectTimePart : ListPartPage<TimeEntry>
{
    protected override void Build(ListBuilder<TimeEntry> list)
    {
        list.Column(e => e.Date).Width(140);
        list.Column(e => e.TaskNo).Width(200);
        list.Column(e => e.Hours).Format("N2").Width(100);
        list.Column(e => e.Person);
        list.Column(e => e.Description);
        list.Column(e => e.Billable).Width(90);
        list.OrderBy(e => e.Date, descending: true);
        list.Paging(PagingMode.Pages, 10);
    }
}
