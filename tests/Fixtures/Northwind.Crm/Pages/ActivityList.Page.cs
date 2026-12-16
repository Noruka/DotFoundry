using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Page(UsageCategory.Tasks, DelayedInsert = true), Caption("Activities")]
public class ActivityList : ListPage<Activity>
{
    protected override void Build(ListBuilder<Activity> list)
    {
        list.Column(a => a.EntryNo).Width(90);
        list.Column(a => a.Date).Width(130);
        list.Column(a => a.Type).Width(120);
        list.Column(a => a.AccountNo).Width(200);
        list.Column(a => a.RelatedType).Width(140);
        list.Column(a => a.RelatedNo).Width(160);
        list.Column(a => a.Subject);
        list.Column(a => a.Owner);
        list.Column(a => a.Done).Width(90);
        list.OrderBy(a => a.Date, descending: true);
    }

    [PageAction("Mark done", Icon = Icon.Check, Promoted = true)]
    public void MarkDone(IQueryable<Activity> selected)
    {
        foreach (var activity in selected) activity.Done = true;
    }
}
