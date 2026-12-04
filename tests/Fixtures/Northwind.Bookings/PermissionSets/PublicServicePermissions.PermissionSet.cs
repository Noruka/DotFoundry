using DotFoundry.Security;

namespace Northwind.Bookings;

/// <summary>What the Anonymous role needs for the public catalog: read the services and open that page.</summary>
[PermissionSet("NW-BOOKINGS-PUBLIC", "Northwind Bookings: public service catalogue")]
public sealed class PublicServicePermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.Table<Service>(TablePermission.Read).Page<PublicServiceList>();
}
