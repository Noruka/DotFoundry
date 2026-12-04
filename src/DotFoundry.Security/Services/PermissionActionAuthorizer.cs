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
/// With licensing, the extension that declares the action (or the page's) must have a usable license: an expired
/// extension can be read but does not run actions.
/// </summary>
public sealed class PermissionActionAuthorizer(IPermissions permissions, IMetadataModelProvider? models = null) : IPageActionAuthorizer
{
    public ValueTask<bool> IsAllowedAsync(PageMetadata page, PageActionMetadata action, ICurrentUser user, CancellationToken cancellationToken = default)
    {
        if (permissions is PrincipalPermissions principal)
        {
            var assembly = action.Method.DeclaringType?.Assembly;
            var extension = models?.Current.Extensions.FirstOrDefault(e => e.Assembly == assembly) ?? page.Extension;
            if (principal.LicenseOf(extension) is { } license && !(license.IsUsable && license.HasSeat))
                return ValueTask.FromResult(false);
        }
        return ValueTask.FromResult(ActionPermissions.IsAllowed(permissions, page, action.EffectivePermission));
    }
}
