using Microsoft.EntityFrameworkCore;
using DotFoundry.Extensions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Platform;
using DotFoundry.Security.Services;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Platform;

/// <summary>
/// Where and for whom the security screens work: in an environment, for platform staff and the owners of its
/// organization, with the shared roles and sets plus that organization's; in the admin center, with whatever the
/// acting user administers (<see cref="AdminCenterScope"/>).
/// </summary>
public sealed class SecurityHere(IAdminCenterAccess access, ICurrentUser user, EnvironmentAccessor session, PlatformIdentityOptions? identity = null)
{
    private AdminCenterScope? _scope;

    public AdminCenterScope Scope => _scope ??= access.Scope(user);

    /// <summary>Whether the session is in the admin center.</summary>
    public bool InCenter => session.Current.IsControlPlane;

    /// <summary>
    /// Whether people and their organizations come from the identity provider (Oidc with an organizations claim),
    /// which owns them.
    /// </summary>
    public bool ExternalPeople => identity?.ExternalOrganizations == true;

    /// <summary>Whether sign-in goes through an external provider: there are no local passwords.</summary>
    public bool ExternalSignIn => identity?.ExternalSignIn == true;

    /// <summary>The organization of the session's environment; null in the admin center.</summary>
    public string? Organization => InCenter ? null : session.Current.CustomerCode;

    public EnvironmentRuntime Environment => session.Current;

    /// <summary>Whether the acting user can use the security screens here.</summary>
    public bool CanManage => InCenter ? Scope.IsAllowed : PlatformErrors.ManagesEnvironment(access, user, session.Current);

    /// <summary>Whether a role or set of that organization is visible here (null, shared: always).</summary>
    public bool Sees(string? owner)
        => owner is null || (InCenter ? Scope.Covers(owner) : string.Equals(owner, Organization, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Throws if the acting user cannot change something of that organization (shared items: platform staff only).
    /// </summary>
    public void RequireEdit(string? owner)
    {
        if (owner is null) Scope.RequireStaff();
        else Scope.Require(owner);
    }

    /// <summary>
    /// The organization of a new item: the requested one, or the environment's (or the owner's only one) if the creator
    /// is not platform staff; null (shared) only for staff.
    /// </summary>
    public string? OwnerForNew(string? requested)
    {
        var code = string.IsNullOrWhiteSpace(requested) ? null : requested.Trim().ToLowerInvariant();
        if (code is null && !Scope.IsStaff)
            code = Organization ?? (Scope.Organizations.Count == 1 ? Scope.Organizations.First() : null);
        if (code is null)
        {
            Scope.RequireStaff();
            return null;
        }
        Scope.Require(code);
        return code;
    }

    /// <summary>
    /// Throws if people and their organizations are managed by the identity provider (Oidc with an
    /// organizations claim): they are changed there (DF0354).
    /// </summary>
    public void RequireLocal()
    {
        if (ExternalPeople)
            throw new PlatformException(T("People and their organizations are managed by the identity provider ({0}): change them there. ({1})",
                identity!.ProviderName, AdminCenterErrors.ManagedByProvider));
    }

    /// <summary>Throws when a password is set with external sign-in, which uses no local passwords (DF0364).</summary>
    public void RequireNoPassword(string? password)
    {
        if (ExternalSignIn && !string.IsNullOrEmpty(password))
            throw new FieldValidationException("Password", T("People sign in with {0}: there are no passwords here. ({1})", identity!.ProviderName, IdentityErrors.ExternalPasswords));
    }
}

/// <summary>Shared logic of the security sources: platform staff and the organization's owners.</summary>
public abstract class AdministratorSource<TEntity>(SecurityHere here) : TableSource<TEntity> where TEntity : TableEntity
{
    protected SecurityHere Here => here;

    public override bool CanAccess(ICurrentUser user) => here.CanManage;

    /// <summary>A list of names for a text column.</summary>
    protected static string Join(IEnumerable<string> values) => string.Join(", ", values);
}
