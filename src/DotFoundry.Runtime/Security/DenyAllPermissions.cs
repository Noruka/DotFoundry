using DotFoundry.Security;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Security;

/// <summary>
/// No permissions at all. What endpoints reachable from the network (API, MCP, symbol feed, webhook subscriptions) use
/// when no <see cref="IPermissions"/> is registered, so a host that forgot to register security refuses instead of
/// allowing everything.
/// </summary>
public sealed class DenyAllPermissions : IPermissions
{
    public static readonly DenyAllPermissions Instance = new();
    public bool Can(Type entityType, TablePermission permission) => false;
    public bool CanRun(Type pageType) => false;
    public bool IsSuper => false;

    public void Require(Type entityType, TablePermission permission)
        => throw new PermissionDeniedException(T("Security is not configured on this host: nothing can be read or changed."));

    public void RequireRun(Type pageType)
        => throw new PermissionDeniedException(T("Security is not configured on this host: nothing can be read or changed."));
}
