using DotFoundry.Security;

namespace DotFoundry.Tests.Support;

/// <summary>
/// Test permissions: everything allowed except reading (or whatever is given) the listed tables; no page is denied.
/// </summary>
public sealed class DenyTables(params Type[] denied) : IPermissions
{
    public bool IsSuper => false;
    public bool Can(Type entityType, TablePermission permission) => !denied.Contains(entityType) || permission == TablePermission.None;
    public bool CanRun(Type pageType) => true;
    public void Require(Type entityType, TablePermission permission)
    {
        if (!Can(entityType, permission)) throw new PermissionDeniedException($"No {permission} permission on {entityType.Name}.");
    }
    public void RequireRun(Type pageType) { }
}
