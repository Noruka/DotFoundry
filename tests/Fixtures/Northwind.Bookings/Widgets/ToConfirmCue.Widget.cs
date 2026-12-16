using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

[Caption("To confirm")]
public class ToConfirmCue : CueWidget<Booking>
{
    protected override void Build(CueBuilder<Booking> cue) => cue
        .Where(b => b.Status, FilterOperator.Equals, BookingStatus.Requested).Icon(Icon.CalendarClock).Description("Waiting for confirmation").OpensPage<BookingList>();
}
