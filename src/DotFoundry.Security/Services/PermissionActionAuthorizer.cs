using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Actions;

namespace DotFoundry.Security.Services;

/// <summary>
/// The page action authorizer on top of RBAC permissions: an action is shown and runs if the acting user can open the
/// page and has what <c>[PageAction(Permission = "…")]</c> declares (<see cref="ActionPermissions"/>) or, when nothing
/// is declared, what the area requires (<see cref="PageActionMetadata.EffectivePermission"/>: Modify in Process, Read
/// elsewhere). Replaces the runtime's <c>AllowAllActions</c> when security is registered.
/// </summary>
public sealed class PermissionActionAuthorizer(IPermissions permissions) : IPageActionAuthorizer
{
    public ValueTask<bool> IsAllowedAsync(PageMetadata page, PageActionMetadata action, ICurrentUser user, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(ActionPermissions.IsAllowed(permissions, page, action.EffectivePermission));
}
