using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Bookings;

[Page, Caption("Booking")]
public class BookingCard : CardPage<Booking>
{
    protected override void Build(CardBuilder<Booking> card)
    {
        card.Group("Appointment", g =>
        {
            g.Description("End time and price come from the service; the resource must be free and open.");
            g.Field(b => b.No);
            g.Field(b => b.ResourceCode).Importance(Importance.Promoted);
            g.Field(b => b.ServiceCode).Importance(Importance.Promoted);
            g.Field(b => b.Date).Importance(Importance.Promoted);
            g.Field(b => b.StartTime);
            g.Field(b => b.EndTime).ReadOnly();
            g.Field(b => b.Status).Control(FieldControl.Select);
            g.Field(b => b.Attendees).Control(FieldControl.Stepper).Range(1, 100);
        });
        card.Group("Customer", g =>
        {
            g.Field(b => b.CustomerName);
            g.Field(b => b.CustomerEmail).Control(FieldControl.Email);
            g.Field(b => b.CustomerPhone).Control(FieldControl.Phone);
            g.Field(b => b.Notes).Control(FieldControl.Textarea).FullWidth();
        });
        card.Group("Payment", g =>
        {
            g.Field(b => b.Price).Control(FieldControl.Currency);
            g.Field(b => b.Paid).Control(FieldControl.Switch);
        });
        card.FactBox<BookingResourceFactBox>().Link<Resource>(r => r.Code, b => b.ResourceCode);
    }

    [PageAction("Check in", Icon = Icon.DoorOpen, Promoted = true, Permission = "Modify")]
    public void CheckIn(Booking booking) => BookingDesk.CheckIn([booking]);

    [PageAction("Complete", Icon = Icon.CircleCheck, Promoted = true, Permission = "Modify")]
    public void Complete(Booking booking)
    {
        if (booking.Status != BookingStatus.CheckedIn)
            throw new PlatformException(T("Only checked-in bookings can be completed."));
        booking.SetStatus(BookingStatus.Completed);
    }

    [PageAction("Move to next day", Icon = Icon.CalendarArrowUp, Area = ActionArea.Process, Permission = "Modify")]
    public void NextDay(Booking booking, ActionContext<Booking> context)
    {
        booking.Date = booking.Date.AddDays(1);
        context.Message(T("Moved to {0:d}. The resource availability is checked when saving.", booking.Date));
    }
}
