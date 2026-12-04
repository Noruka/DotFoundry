using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Actions;

namespace DotFoundry.Security.Services;

/// <summary>
/// El autorizador de acciones de página sobre los permisos RBAC: una acción se ve y se ejecuta si quien actúa puede
/// abrir la página y tiene lo que declara <c>[PageAction(Permission = "…")]</c> (<see cref="ActionPermissions"/>) o, sin
/// declarar, lo del área (<see cref="PageActionMetadata.EffectivePermission"/>: Modify en Process, Read en las demás).
/// Sustituye a <c>AllowAllActions</c> del runtime cuando la seguridad está registrada.
/// Con licenciamiento (24/11/2026), la extensión que declara la acción (o la de la página) tiene que tener licencia usable:
/// una extensión vencida se lee pero no ejecuta acciones.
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
