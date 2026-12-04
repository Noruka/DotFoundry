using DotFoundry.Security;

namespace Northwind.Helpdesk;

[PermissionSet("NW-HELPDESK-ADMIN", "Northwind Helpdesk: administrator")]
public sealed class HelpdeskAdminPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.AllTables(TablePermission.All).AllPages();
}
