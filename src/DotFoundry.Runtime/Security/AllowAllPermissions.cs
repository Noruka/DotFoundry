using DotFoundry.Security;

namespace DotFoundry.Runtime.Security;

/// <summary>
/// Permisos totales. Es lo que usa <see cref="TableService"/> cuando el host no registra la seguridad (pruebas y
/// herramientas); el host web registra <c>DotFoundry.Security</c>, que evalúa los conjuntos de permisos de verdad.
/// </summary>
public sealed class AllowAllPermissions : IPermissions
{
    public static readonly AllowAllPermissions Instance = new();
    public bool Can(Type entityType, TablePermission permission) => true;
    public bool CanRun(Type pageType) => true;
    public bool IsSuper => true;
    public void Require(Type entityType, TablePermission permission) { }
    public void RequireRun(Type pageType) { }
}
