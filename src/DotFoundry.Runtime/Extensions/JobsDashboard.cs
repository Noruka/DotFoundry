using Hangfire;
using Hangfire.Dashboard;

namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// Opciones del panel de Hangfire (<c>/jobs</c>). Por defecto Hangfire solo admite peticiones locales, y detrás del
/// proxy de Coolify (con las cabeceras X-Forwarded-*) ninguna petición es local: el panel devolvía 401 sin cuerpo y la
/// pestaña quedaba en blanco (Shiruka, 10/10/2026). Ahora el panel exige el rol que se le pasa (el administrador de
/// la plataforma, con la cookie de sesión) y fuera de desarrollo es de solo lectura: se ven colas y trabajos, no se
/// reencolan ni se borran.
/// </summary>
public static class JobsDashboard
{
    /// <summary>Las opciones del panel: lo abre quien tenga alguno de los roles (el personal de la plataforma, 26/11/2026).</summary>
    public static DashboardOptions Options(bool readOnly, params string[] requiredRoles) => new()
    {
        DashboardTitle = "DotFoundry · Background jobs",
        Authorization = [new RoleDashboardAuthorization(requiredRoles)],
        IsReadOnlyFunc = _ => readOnly,
    };

    private sealed class RoleDashboardAuthorization(string[] roles) : IDashboardAuthorizationFilter
    {
        public bool Authorize(DashboardContext context) => roles.Any(context.GetHttpContext().User.IsInRole);
    }
}
