using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Page(DelayedInsert = true), Caption("Activities")]
public class OpportunityActivitiesPart : ListPartPage<Activity>
{
    protected override void Build(ListBuilder<Activity> list)
    {
        list.Column(a => a.Date).Width(130);
        list.Column(a => a.Type).Width(110);
        list.Column(a => a.Subject);
        list.Column(a => a.Done).Width(80);
        list.OrderBy(a => a.Date, descending: true);
        list.Paging(PagingMode.Pages, 10);
    }
}
