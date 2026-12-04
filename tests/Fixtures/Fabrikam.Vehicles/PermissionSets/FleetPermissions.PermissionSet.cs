using Acme.Customers;
using DotFoundry.Security;

namespace Fabrikam.Vehicles;

/// <summary>
/// A permission set declared in code: when the extension is installed it appears in <c>/system/permission-sets</c> as
/// a system permission set and the administrator assigns it to roles.
/// </summary>
[PermissionSet("FLEET", "Fleet management")]
public sealed class FleetPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions)
    {
        permissions.AllTables(TablePermission.All);     // this extension's tables (vehicle and the customer companion table)
        permissions.AllPages();                          // its pages
        permissions.Table<Customer>(TablePermission.Read).Page<CustomerList>().Page<CustomerCard>();
    }
}
