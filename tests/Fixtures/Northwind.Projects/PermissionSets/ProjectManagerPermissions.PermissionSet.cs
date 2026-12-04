using DotFoundry.Security;

namespace Northwind.Projects;

[PermissionSet("NW-PROJECTS", "Northwind Projects: project manager")]
public sealed class ProjectManagerPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.AllTables(TablePermission.All).AllPages();
}
