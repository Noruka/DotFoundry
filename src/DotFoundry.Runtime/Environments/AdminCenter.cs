using DotFoundry.Extensions;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Environments;

/// <summary>
/// An admin center page: it only opens under <c>/admin</c>, with the control plane runtime, and never inside an
/// environment; all other pages are the opposite. Internal to the platform (not in the SDK), so an extension cannot add
/// pages to the admin center.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AdminCenterPageAttribute : Attribute;

/// <summary>Admin center common parts: where each page goes and the errors (DF0350–DF0359).</summary>
public static class AdminCenter
{
    /// <summary>The admin center's address segment: <c>/admin/…</c>.</summary>
    public const string PathSegment = "admin";

    /// <summary>Whether a page belongs to the admin center.</summary>
    public static bool IsCenterPage(Type pageType) => pageType.IsDefined(typeof(AdminCenterPageAttribute), inherit: false);

    /// <summary>
    /// Whether the page opens where the session is: admin center pages only on the control plane, all others only in customer
    /// environments.
    /// </summary>
    public static bool Fits(Type pageType, EnvironmentRuntime? environment)
        => environment is null || IsCenterPage(pageType) == environment.IsControlPlane;

    /// <summary>What the actor administers, without waiting (implementations answer immediately).</summary>
    public static AdminCenterScope Scope(this IAdminCenterAccess access, ICurrentUser user)
    {
        var scope = access.ScopeAsync(user);
        return scope.IsCompleted ? scope.Result : scope.AsTask().GetAwaiter().GetResult();
    }

    /// <summary>Throws if the actor does not administer the organization (DF0351).</summary>
    public static void Require(this AdminCenterScope scope, string? customerCode)
    {
        if (!scope.IsAllowed)
            throw new PermissionDeniedException(T("You do not have access to the admin center. ({0})", AdminCenterErrors.NoAccess));
        if (!scope.Covers(customerCode))
            throw new PermissionDeniedException(T("You do not manage organization '{0}'. ({1})", customerCode ?? "", AdminCenterErrors.NotYourOrganization));
    }

    /// <summary>Throws if the actor is not platform staff (DF0351): creating or deleting organizations, for example.</summary>
    public static void RequireStaff(this AdminCenterScope scope)
    {
        if (!scope.IsStaff)
            throw new PermissionDeniedException(T("Only platform staff (super administrators and technicians) can do this. ({0})", AdminCenterErrors.NotYourOrganization));
    }
}

/// <summary>Admin center error codes. Not metadata compiler errors.</summary>
public static class AdminCenterErrors
{
    /// <summary>No access to the admin center.</summary>
    public const string NoAccess = "DF0350";

    /// <summary>The organization does not belong to the actor, or the operation is reserved for platform staff.</summary>
    public const string NotYourOrganization = "DF0351";

    /// <summary>Only the super administrator manages super administrators and technicians.</summary>
    public const string StaffOnlyBySuper = "DF0352";

    /// <summary>The organization would be left without an owner.</summary>
    public const string LastOwner = "DF0353";

    /// <summary>
    /// With external organizations (the Hub, or Oidc with the organizations claim), members and people are managed in the
    /// identity provider.
    /// </summary>
    public const string ManagedByProvider = "DF0354";

    /// <summary>An owner cannot delete a production environment.</summary>
    public const string ProductionDelete = "DF0355";

    /// <summary>A platform role (Administrator, Technician, Anonymous) cannot be assigned in an organization or an environment.</summary>
    public const string PlatformRole = "DF0356";

    /// <summary>An API client only enters its organization's environments.</summary>
    public const string ClientEnvironment = "DF0357";
}
