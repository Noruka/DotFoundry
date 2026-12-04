using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

[Page(DelayedInsert = true), Caption("Usage")]
public class SubscriptionUsagePart : ListPartPage<UsageRecord>
{
    protected override void Build(ListBuilder<UsageRecord> list)
    {
        list.Column(u => u.Date).Width(140);
        list.Column(u => u.Metric).Width(160);
        list.Column(u => u.Quantity).Format("N0");
        list.Column(u => u.Billed).Width(90).ReadOnly();
        list.OrderBy(u => u.Date, descending: true);
        list.Paging(PagingMode.Pages, 10);
    }
}
