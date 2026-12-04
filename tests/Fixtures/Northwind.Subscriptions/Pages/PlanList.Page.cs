using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

[Page(UsageCategory.Lists), Caption("Plans")]
public class PlanList : ListPage<Plan>
{
    protected override void Build(ListBuilder<Plan> list)
    {
        list.Column(p => p.Code).Width(130);
        list.Column(p => p.Name);
        list.Column(p => p.Interval).Width(130);
        list.Column(p => p.BasePrice).Format("N2");
        list.Column(p => p.IncludedSeats).Width(140);
        list.Column(p => p.PricePerSeat).Format("N2");
        list.Column(p => p.Features);
        list.Column(p => p.Active).Width(90);
        list.CardPage<PlanCard>();
        list.OrderBy(p => p.BasePrice);
    }
}
