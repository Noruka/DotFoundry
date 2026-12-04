using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Extensions;

namespace DotFoundry.Security.Services;

/// <summary>Identidad de un proceso del sistema (jobs de Hangfire, arranque): sin usuario, con todos los permisos.</summary>
public static class SystemUser
{
    public const string AuthenticationType = "DotFoundry.System";
    public static ClaimsPrincipal Principal { get; } = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "System")], AuthenticationType));
}

/// <summary>
/// <see cref="ICurrentUser"/> del host web. La identidad sale, por este orden, del estado de autenticación del circuito
/// de Blazor (una persona con cookie), de la petición HTTP (la API con un token de OpenIddict, los endpoints de cuenta)
/// o, si no hay ninguna de las dos y el ámbito es de un proceso (<c>ScopeIdentity.IsSystem</c>, un job), del usuario del
/// sistema; si no, anónima; antes que todo, la identidad fijada para
/// el ámbito (<see cref="DotFoundry.Runtime.Security.ScopeIdentity"/>, un trabajo que actúa como quien lo pidió). Se resuelve una vez por ámbito.
/// </summary>
public sealed class PrincipalCurrentUser(IServiceProvider services, IHttpContextAccessor http) : ICurrentUser
{
    private ClaimsPrincipal? _principal;
    private bool _watching;

    /// <summary>La de un enlace incrustado si el circuito lo canjeó (<see cref="EmbeddedPrincipal"/>); si no, la de la sesión o el token.</summary>
    public ClaimsPrincipal Principal => services.GetService<EmbeddedPrincipal>()?.Principal ?? (_principal ??= Resolve());

    public Guid UserId => Guid.TryParse(Principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? Principal.FindFirstValue("sub"), out var id) ? id : Guid.Empty;

    public string DisplayName => Principal.FindFirstValue(SecurityClaims.DisplayName) ?? Principal.Identity?.Name ?? "Anonymous";

    public string? UserCode => Principal.FindFirstValue(SecurityClaims.UserCode);

    public IReadOnlyCollection<string> Roles => Principal.Identities
        .SelectMany(identity => identity.FindAll(identity.RoleClaimType))
        .Select(claim => claim.Value)
        .Distinct(StringComparer.Ordinal)
        .ToList();

    private ClaimsPrincipal Resolve()
    {
        // Un trabajo que actúa como un usuario (un informe de la bandeja, 13/11/2026) fija su identidad antes de usarla.
        var scope = services.GetService<DotFoundry.Runtime.Security.ScopeIdentity>();
        if (scope?.Principal is { } fixedPrincipal)
            return fixedPrincipal;
        var state = services.GetService<AuthenticationStateProvider>();
        if (state is not null)
        {
            try
            {
                var task = state.GetAuthenticationStateAsync();
                // Un circuito tiene siempre estado (autenticado o anónimo); se usa tal cual. Si cambia (la revalidación lo
                // deja anónimo, 03/12/2026), se vuelve a leer y los permisos se recalculan.
                if (task.IsCompletedSuccessfully)
                {
                    if (!_watching)
                    {
                        _watching = true;
                        state.AuthenticationStateChanged += _ => _principal = null;
                    }
                    return task.Result.User;
                }
            }
            catch (InvalidOperationException)
            {
                // No es un circuito de Blazor: el proveedor no tiene estado.
            }
        }
        if (http.HttpContext?.User is { Identity.IsAuthenticated: true } user)
            return user;
        // Sin circuito ni petición: el sistema solo si el ámbito es de un proceso de la plataforma; si no, nadie (03/12/2026,
        // auditoría S-03: antes cualquier ámbito sin identidad actuaba con todos los permisos).
        if (http.HttpContext is null && scope?.IsSystem == true)
            return SystemUser.Principal;
        return new ClaimsPrincipal(new ClaimsIdentity());
    }
}

/// <summary>Claims propios de la plataforma.</summary>
public static class SecurityClaims
{
    public const string DisplayName = "dotfoundry:display_name";
    public const string UserCode = "dotfoundry:user_code";
}
