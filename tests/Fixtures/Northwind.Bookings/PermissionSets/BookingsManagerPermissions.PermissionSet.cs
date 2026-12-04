using DotFoundry.Security;

namespace Northwind.Bookings;

[PermissionSet("NW-BOOKINGS", "Northwind Bookings: manager")]
public sealed class BookingsManagerPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.AllTables(TablePermission.All).AllPages();
}
