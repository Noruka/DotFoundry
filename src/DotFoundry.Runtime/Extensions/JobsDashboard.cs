using Hangfire;
using Hangfire.Dashboard;

namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// Options for the Hangfire dashboard (<c>/jobs</c>). By default Hangfire only accepts local requests, and behind a
/// reverse proxy (with X-Forwarded-* headers) no request is local, so the dashboard returned an empty 401 and the tab
/// stayed blank. The dashboard requires the given role (platform staff, with the session cookie) and outside development
/// it is read-only: queues and jobs are visible but cannot be requeued or deleted.
/// </summary>
public static class JobsDashboard
{
    /// <summary>The dashboard options: anyone with one of the roles (platform staff) can open it.</summary>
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
