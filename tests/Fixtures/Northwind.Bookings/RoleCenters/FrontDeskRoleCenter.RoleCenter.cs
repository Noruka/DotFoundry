using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

[Profile("NW FRONT DESK", Caption = "Front desk"), Caption("Front Desk")]
public class FrontDeskRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter)
    {
        roleCenter.Widget<TodayBookingsCue>();
        roleCenter.Widget<ToConfirmCue>();
        roleCenter.Widget<RevenueThisMonthCue>();
        roleCenter.Widget<NoShowsCue>();
        roleCenter.Widget<TodayScheduleList>().Size(6, 9);
        roleCenter.Widget<BookingsByResourceChart>().Size(4, 9);
        roleCenter.Widget<FrontDeskLinks>().Size(2, 9);
    }
}
