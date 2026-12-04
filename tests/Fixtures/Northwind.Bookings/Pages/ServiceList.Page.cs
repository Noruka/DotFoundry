using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

[Page(UsageCategory.Lists), Caption("Services")]
public class ServiceList : ListPage<Service>
{
    protected override void Build(ListBuilder<Service> list)
    {
        list.Column(s => s.Code).Width(110);
        list.Column(s => s.Name);
        list.Column(s => s.DurationMinutes).Width(140);
        list.Column(s => s.BufferMinutes).Width(130);
        list.Column(s => s.Price).Format("N2").Width(110);
        list.Column(s => s.RequiresConfirmation).Width(180);
        list.Column(s => s.Online).Width(140);
        list.CardPage<ServiceCard>();
        list.OrderBy(s => s.Name);
    }
}
