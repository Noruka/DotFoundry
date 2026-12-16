using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

[Caption("Revenue this month")]
public class RevenueThisMonthCue : CueWidget<Booking>
{
    protected override void Build(CueBuilder<Booking> cue) => cue
        .Where(b => b.Status, FilterOperator.Equals, BookingStatus.Completed).Where(b => b.Date, FilterOperator.DateIs, "ThisMonth")
        .Sum(b => b.Price).Format("N2").Icon(Icon.Banknote).Description("Completed bookings").OpensPage<BookingList>();
}
