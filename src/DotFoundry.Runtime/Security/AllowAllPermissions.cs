using DotFoundry.Security;

namespace DotFoundry.Runtime.Security;

/// <summary>
/// Full permissions. <see cref="TableService"/> uses it when the host does not register security (tests and tools);
/// the web host registers <c>DotFoundry.Security</c>, which evaluates the actual permission sets.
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
