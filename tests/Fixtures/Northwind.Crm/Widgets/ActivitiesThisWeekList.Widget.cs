using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Caption("My activities this week")]
public class ActivitiesThisWeekList : ListWidget<Activity>
{
    protected override void Build(ListWidgetBuilder<Activity> list)
    {
        list.Where(a => a.Date, FilterOperator.DateIs, "ThisWeek").Where(a => a.Done, FilterOperator.IsFalse);
        list.Column(a => a.Date);
        list.Column(a => a.Subject);
        list.Column(a => a.AccountName);
        list.OrderBy(a => a.Date).Take(6);
    }
}
