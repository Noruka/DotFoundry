using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

[Page(DelayedInsert = true), Caption("Services")]
public class ResourceServicesPart : ListPartPage<ResourceService>
{
    protected override void Build(ListBuilder<ResourceService> list)
    {
        list.Column(s => s.ServiceCode).Width(220);
        list.Column(s => s.ServiceName);
        list.OrderBy(s => s.ServiceCode);
    }
}
