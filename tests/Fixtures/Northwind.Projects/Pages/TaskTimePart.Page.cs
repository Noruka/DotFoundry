using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

[Page(DelayedInsert = true), Caption("Time")]
public class TaskTimePart : ListPartPage<TimeEntry>
{
    protected override void Build(ListBuilder<TimeEntry> list)
    {
        list.Column(e => e.Date).Width(140);
        list.Column(e => e.Hours).Format("N2").Width(100);
        list.Column(e => e.Person);
        list.Column(e => e.Description);
        list.OrderBy(e => e.Date, descending: true);
        list.Paging(PagingMode.Pages, 10);
    }
}
