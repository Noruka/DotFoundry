using DotFoundry.Security;

namespace Northwind.Subscriptions;

[PermissionSet("NW-PLANS-READ", "Northwind Subscriptions: plan catalogue (read)")]
public sealed class PlanReadPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.Table<Plan>(TablePermission.Read).Page<PlanList>().Page<PlanCard>();
}
