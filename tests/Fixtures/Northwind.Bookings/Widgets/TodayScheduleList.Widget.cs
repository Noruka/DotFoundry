using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

[Caption("Today's schedule")]
public class TodayScheduleList : ListWidget<Booking>
{
    protected override void Build(ListWidgetBuilder<Booking> list)
    {
        list.Where(b => b.Date, "t").Where(b => b.Status, Booking.ActiveFilter);
        list.Column(b => b.StartTime);
        list.Column(b => b.ResourceName);
        list.Column(b => b.CustomerName);
        list.Column(b => b.Status).Control(FieldControl.Badge);
        list.OrderBy(b => b.StartTime).Take(10);
    }
}
