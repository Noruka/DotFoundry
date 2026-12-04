using DotFoundry.Security;

namespace Northwind.Crm;

[PermissionSet("NW-CRM-READ", "Northwind CRM: read only")]
public sealed class CrmReadPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.AllTables(TablePermission.Read).AllPages().AllReports();
}
