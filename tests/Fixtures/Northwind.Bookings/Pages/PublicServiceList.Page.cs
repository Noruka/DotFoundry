using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

/// <summary>
/// Public service catalog (<c>PageAccess.Public</c>): a read-only list with no sign-in at
/// <c>/{tenant}/{environment}/public/our-services</c>, showing only services bookable online (<c>SourceTableView</c>, a
/// fixed filter the visitor cannot remove). The Anonymous role needs the NW-BOOKINGS-PUBLIC permission set.
/// </summary>
[Page(Access = PageAccess.Public), Caption("Our services")]
public class PublicServiceList : ListPage<Service>
{
    protected override void Build(ListBuilder<Service> list)
    {
        list.Column(s => s.Name);
        list.Column(s => s.DurationMinutes).Width(140);
        list.Column(s => s.Price).Format("N2").Width(110);
        list.Column(s => s.RequiresConfirmation).Width(180);
        list.SourceTableView(v => v.Where(s => s.Online, "Yes"));
        list.OrderBy(s => s.Name);
    }
}
