using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Bookings;

[Page(UsageCategory.Lists), Caption("Bookings")]
public class BookingList : ListPage<Booking>
{
    protected override void Build(ListBuilder<Booking> list)
    {
        list.Column(b => b.No).Width(90);
        list.Column(b => b.Date).Width(130);
        list.Column(b => b.StartTime).Width(100);
        list.Column(b => b.EndTime).Width(100);
        list.Column(b => b.ResourceName);
        list.Column(b => b.ServiceName);
        list.Column(b => b.CustomerName);
        list.Column(b => b.Status).Control(FieldControl.Badge).Width(130);
        list.Column(b => b.Price).Format("N2").Width(110);
        list.Column(b => b.Paid).Width(80);
        list.View("Today", v => v.Where(b => b.Date, "t").Where(b => b.Status, Booking.ActiveFilter));
        list.View("Upcoming", v => v.Where(b => b.Date, "t..").Where(b => b.Status, Booking.ActiveFilter));
        list.View("Unpaid", v => v.Where(b => b.Status, "Completed").Where(b => b.Paid, "No"));
        list.FilterField(b => b.CustomerEmail);
        list.CardPage<BookingCard>();
        list.OrderBy(b => b.Date, descending: true);
        list.Paging(PagingMode.Pages, 50);
        list.FactBox<BookingResourceFactBox>().Link<Resource>(r => r.Code, b => b.ResourceCode);
    }

    [PageAction("Confirm", Icon = Icon.CalendarCheck, Promoted = true, Permission = "Modify")]
    public void Confirm(IQueryable<Booking> selected)
    {
        foreach (var booking in selected.Where(b => b.Status == BookingStatus.Requested)) booking.SetStatus(BookingStatus.Confirmed);
    }

    [PageAction("Check in", Icon = Icon.DoorOpen, Promoted = true, Permission = "Modify")]
    public void CheckIn(IQueryable<Booking> selected) => BookingDesk.CheckIn(selected.ToList());

    [PageAction("Cancel", Icon = Icon.CalendarX, Group = "Status", Confirm = "Cancel {count} booking(s)?", Destructive = true, Permission = "Modify")]
    public void Cancel(IQueryable<Booking> selected)
    {
        foreach (var booking in selected.Where(b => !Booking.Inactive.Contains(b.Status) && b.Status != BookingStatus.Completed)) booking.SetStatus(BookingStatus.Cancelled);
    }

    [PageAction("Mark as paid", Icon = Icon.Banknote, Group = "Status", Permission = "Modify")]
    public void MarkPaid(IQueryable<Booking> selected)
    {
        foreach (var booking in selected) booking.Paid = true;
    }

    [PageAction("Revenue", Icon = Icon.ChartLine, Area = ActionArea.Reports)]
    public void Revenue(ActionContext<Booking> context)
    {
        var done = context.Data.Query<Booking>().Where(b => b.Status == BookingStatus.Completed);
        var total = done.Sum(b => (decimal?)b.Price) ?? 0;
        var unpaid = done.Where(b => !b.Paid).Sum(b => (decimal?)b.Price) ?? 0;
        context.Message(T("{0} completed bookings, {1:N2} billed, {2:N2} still unpaid.", done.Count(), total, unpaid));
    }
}
