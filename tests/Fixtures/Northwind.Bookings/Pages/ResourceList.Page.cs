using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Bookings;

[Page(UsageCategory.Lists), Caption("Resources")]
public class ResourceList : ListPage<Resource>
{
    protected override void Build(ListBuilder<Resource> list)
    {
        list.Column(r => r.Code).Width(110);
        list.Column(r => r.Name);
        list.Column(r => r.Kind).Width(120);
        list.Column(r => r.Capacity).Width(100);
        list.Column(r => r.OpensAt).Width(110);
        list.Column(r => r.ClosesAt).Width(110);
        list.Column(r => r.WorkingDays);
        list.Column(r => r.NextBooking);
        list.Column(r => r.Active).Width(90);
        list.CardPage<ResourceCard>();
        list.OrderBy(r => r.Name);
    }

    [PageAction("Free slots today", Icon = Icon.CalendarSearch, Area = ActionArea.Reports)]
    public void FreeSlots(Resource resource, ActionContext<Resource> context, IAvailability availability, TimeProvider clock)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var slots = availability.FreeSlots(context.Data, resource, today, TimeSpan.FromMinutes(30));
        context.Message(slots.Count == 0 ? T("{0} is fully booked today.", resource.Name) : T("{0} free at {1}.", resource.Name, string.Join(", ", slots.Take(8).Select(s => s.ToString("HH:mm")))));
    }
}
