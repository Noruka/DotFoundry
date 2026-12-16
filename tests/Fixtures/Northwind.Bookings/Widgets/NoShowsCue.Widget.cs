using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

[Caption("No-shows (30 days)")]
public class NoShowsCue : CueWidget<Booking>
{
    protected override void Build(CueBuilder<Booking> cue) => cue
        .Where(b => b.Status, FilterOperator.Equals, BookingStatus.NoShow).Where(b => b.Date, FilterOperator.InLast, 30, "Days")
        .Icon(Icon.UserX).Description("Did not come").OpensPage<BookingList>();
}
