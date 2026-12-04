using DotFoundry.Security;

namespace Northwind.Bookings;

[PermissionSet("NW-BOOKINGS-DESK", "Northwind Bookings: front desk")]
public sealed class FrontDeskPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions
        .Table<Booking>(TablePermission.Read | TablePermission.Insert | TablePermission.Modify)
        .Table<Resource>(TablePermission.Read).Table<Service>(TablePermission.Read).Table<ResourceService>(TablePermission.Read)
        .Page<BookingList>().Page<BookingCard>().Page<BookingResourceFactBox>().Page<ResourceList>().Page<ServiceList>();
}
