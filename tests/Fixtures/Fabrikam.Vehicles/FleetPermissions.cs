using Acme.Customers;
using DotFoundry.Security;

namespace Fabrikam.Vehicles;

/// <summary>
/// Un conjunto de permisos declarado en código: al instalar la extensión
/// aparece en <c>/system/permission-sets</c> como conjunto del sistema y el administrador lo asigna a roles.
/// </summary>
[PermissionSet("FLEET", "Fleet management")]
public sealed class FleetPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions)
    {
        permissions.AllTables(TablePermission.All);     // las tablas de esta extensión (vehicle y la compañera de customer)
        permissions.AllPages();                          // sus páginas
        permissions.Table<Customer>(TablePermission.Read).Page<CustomerList>().Page<CustomerCard>();
    }
}
