using System.Security.Claims;

namespace DotFoundry.Runtime.Security;

/// <summary>
/// Makes what runs in a scope (a background job) act as a specific user, with their roles and permissions (inbox
/// reports run as the user who requested them). Implemented by DotFoundry.Security; without security registered
/// (tests) it changes nothing and execution continues.
/// </summary>
public interface IUserImpersonation
{
    /// <summary>Sets the scope's identity; false if the user no longer exists or cannot sign in.</summary>
    Task<bool> ImpersonateAsync(Guid userId, CancellationToken cancellationToken = default);
}

public sealed class NoUserImpersonation : IUserImpersonation
{
    public Task<bool> ImpersonateAsync(Guid userId, CancellationToken cancellationToken = default) => Task.FromResult(true);
}

/// <summary>
/// The identity set for a scope with no request or circuit (a job): the security <c>ICurrentUser</c> checks it first.
/// When empty, each one keeps its own.
/// </summary>
public sealed class ScopeIdentity
{
    public ClaimsPrincipal? Principal { get; set; }

    /// <summary>
    /// The scope is a platform process: without a <see cref="Principal"/>, the system user acts. Set by
    /// <c>EnvironmentRuntime.CreateScope</c>; an unmarked scope with no circuit or request is anonymous.
    /// </summary>
    public bool IsSystem { get; set; }
}
