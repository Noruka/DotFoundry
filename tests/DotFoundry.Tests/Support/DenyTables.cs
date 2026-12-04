using DotFoundry.Security;

namespace DotFoundry.Tests.Support;

/// <summary>Permisos de prueba: todo permitido salvo leer (o lo que sea) las tablas dichas; ninguna página se niega.</summary>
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
