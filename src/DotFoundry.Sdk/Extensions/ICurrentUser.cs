using System.Security.Claims;

namespace DotFoundry.Extensions;

/// <summary>
/// Who is acting: a signed-in person (cookie), a machine-to-machine client (OpenIddict token) or a system process (a
/// Hangfire job, startup). Table system fields are filled with <see cref="UserId"/>.
/// </summary>
public interface ICurrentUser
{
    /// <summary>Id of the user or M2M client, or <see cref="Guid.Empty"/> when a process is acting.</summary>
    Guid UserId { get; }
    string DisplayName { get; }

    /// <summary>The identity with its claims (roles included). A process has an anonymous identity.</summary>
    ClaimsPrincipal Principal { get; }

    /// <summary>Role names of the caller (role claims).</summary>
    IReadOnlyCollection<string> Roles { get; }

    /// <summary>
    /// The person's short code (<c>ADMIN</c>, <c>EVA</c>), the one stored by <see cref="Tables.UserCodeAttribute"/> fields
    /// and referred to by the <c>%me</c> filter. Null for an M2M client or a system process.
    /// </summary>
    string? UserCode { get; }
}

/// <summary>
/// Current environment: each environment (Production or Sandbox) of a customer is its own database, with its own
/// installed extensions and companies. Set by the user's session or the job.
/// </summary>
public interface ITenantContext
{
    /// <summary>Name of the current environment (<c>production</c>, <c>sandbox-test</c>...).</summary>
    string TenantId { get; }
}

/// <summary>
/// Current company within the environment. Per-company tables are filtered by it and new rows are assigned to it.
/// <c>null</c> when a process without a company is acting (a platform job, the admin center): nothing is filtered then.
/// </summary>
public interface ICompanyContext
{
    string? CompanyName { get; }
}
