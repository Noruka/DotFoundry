using DotFoundry.Security;

namespace Northwind.Crm;

[PermissionSet("NW-CRM", "Northwind CRM: full access")]
public sealed class CrmPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.AllTables(TablePermission.All).AllPages().AllReports();
}
