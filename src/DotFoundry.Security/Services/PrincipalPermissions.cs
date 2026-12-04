using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Licensing;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Licensing;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Services;

/// <summary>
/// <see cref="IPermissions"/> of whoever acts in this scope: translates the table or page class into its name in the
/// permission sets (<c>schema.table</c>, the page's type name) and asks the effective permissions of their roles. A
/// system process (no identity) can do everything; an anonymous visitor, what the <c>Anonymous</c> role grants. With
/// licensing, the license of the extension that owns the table, page or report limits what the roles grant: without a
/// usable license it is read-only and without a seat nothing is visible; and whoever does not belong to the
/// environment's organization can do nothing in it. In an environment a person has their platform roles plus those
/// assigned in their organization or in that environment (<see cref="RoleAssignments"/>); in the admin center, whoever
/// gets in can do everything and the sources filter what they see. Admin center pages only open in the admin center and
/// the rest only in environments (<see cref="AdminCenter.Fits"/>).
/// </summary>
public sealed class PrincipalPermissions(ICurrentUser user, PermissionCache cache, IMetadataModelProvider models,
    IEntitlements? entitlements = null, IEnvironmentMembership? membership = null, EnvironmentAccessor? session = null,
    RoleAssignments? assignments = null, IAdminCenterAccess? center = null) : IPermissions
{
    private EffectivePermissions? _effective;
    private System.Security.Claims.ClaimsPrincipal? _for;
    private int _version;
    private bool _resolved;

    /// <summary>Fixed permissions (no user or cache), for tests and tools.</summary>
    public static PrincipalPermissions For(EffectivePermissions effective, IMetadataModelProvider models)
        => new(null!, null!, models) { _effective = effective };

    /// <summary>Fixed permissions of a specific identity (an embedded one, for example), for tests.</summary>
    public static PrincipalPermissions For(EffectivePermissions effective, IMetadataModelProvider models, ICurrentUser user)
        => new(user, null!, models) { _effective = effective, _for = user.Principal };

    /// <summary>Fixed permissions of an identity with licenses, for tests.</summary>
    public static PrincipalPermissions For(EffectivePermissions effective, IMetadataModelProvider models, ICurrentUser user, IEntitlements entitlements)
        => new(user, null!, models, entitlements) { _effective = effective, _for = user.Principal };

    /// <summary>
    /// A signed-in person, by their roles and the LOGIN set; an API client, by its roles only; a system process,
    /// everything; an anonymous visitor (a public page), what the <see cref="SecurityDefaults.AnonymousRole"/> system role grants.
    /// </summary>
    private EffectivePermissions Effective
    {
        get
        {
            // The identity can change within a circuit: an embed link's identity is set when the link is redeemed.
            if (user is not null && !ReferenceEquals(_for, user.Principal))
            {
                _for = user.Principal;
                _effective = null;
            }
            // A circuit lives for hours: a change to sets or roles must reach it immediately.
            if (cache is not null && _version != cache.Version)
            {
                _version = cache.Version;
                if (_resolved) _effective = null;
            }
            if (_effective is null)
            {
                _effective = Resolve();
                _resolved = true;
            }
            return _effective;
        }
    }

    /// <summary>An embedded circuit is read-only, even if its client's roles grant more.</summary>
    private bool ReadOnly => user is not null && EmbeddedPrincipal.IsEmbedded(user.Principal);

    private EffectivePermissions Resolve()
    {
        var principal = user.Principal;
        if (principal.Identity?.IsAuthenticated != true)
            return principal.Identity?.AuthenticationType == SystemUser.AuthenticationType ? EffectivePermissions.Super : cache.For([SecurityDefaults.AnonymousRole]);
        if (session is not null && membership?.IsMember(principal, session.Current) == false)
            return EffectivePermissions.None;
        if (principal.HasClaim(c => c.Type == SecurityDefaults.ClientIdClaim))
            return cache.For(user.Roles);
        // In the admin center tables are virtual and each source filters by organization: whoever gets in can do
        // everything.
        if (session?.Current.IsControlPlane == true && center is not null)
            return center.Scope(user).IsAllowed ? EffectivePermissions.Super : cache.ForSignedIn([]);
        return cache.ForSignedIn(RolesHere());
    }

    /// <summary>The platform roles plus those assigned in the session's organization or environment.</summary>
    private IReadOnlyCollection<string> RolesHere()
    {
        if (assignments is null || session is null || session.Current.IsControlPlane || user.UserId == Guid.Empty)
            return user.Roles;
        var scoped = assignments.RolesIn(user.UserId, session.Current.CustomerCode, session.Current.Name);
        return scoped.Count == 0 ? user.Roles : [.. user.Roles.Union(scoped, StringComparer.Ordinal)];
    }

    public bool IsSuper => !ReadOnly && Effective.IsSuper;

    public bool Can(Type entityType, TablePermission permission)
    {
        if (permission == TablePermission.None) return true;
        // A query can be read if all of its source tables can be read, and nothing else.
        if (models.Current.FindTable(entityType) is { Query: { } query })
            return permission == TablePermission.Read && query.Sources.All(source => Can(source.ClrType, TablePermission.Read));
        return (!ReadOnly || permission == TablePermission.Read) && Effective.Can(TableName(entityType), permission)
            && Licensed(models.Current.FindTable(entityType)?.Extension, permission);
    }

    /// <summary>
    /// Indirect permissions: they only count in the code that declares them; an embedded reader has none.
    /// </summary>
    public TablePermission Indirect(Type entityType)
    {
        if (ReadOnly) return TablePermission.None;
        var indirect = Effective.Indirect(TableName(entityType));
        foreach (var permission in new[] { TablePermission.Read, TablePermission.Insert, TablePermission.Modify, TablePermission.Delete })
            if (indirect.HasFlag(permission) && !Licensed(models.Current.FindTable(entityType)?.Extension, permission))
                indirect &= ~permission;
        return indirect;
    }

    public bool CanRun(Type pageType) => AdminCenter.Fits(pageType, session?.Current) && Effective.CanRun(PageName(pageType))
        && Licensed(models.Current.FindPage(PageName(pageType))?.Extension, TablePermission.Read);

    /// <summary>Running a report: a report entry with its name or <c>*</c>.</summary>
    public bool CanRunReport(Type reportType) => Effective.CanRunReport(reportType.FullName!) && Licensed(models.Current.FindReport(reportType)?.Extension, TablePermission.Read);

    /// <summary>Running a page by name (the full type name), for rules written as text.</summary>
    public bool CanRunPage(string pageName) => (models.Current.FindPage(pageName) is not { } page || AdminCenter.Fits(page.ClrType, session?.Current))
        && Effective.CanRun(pageName) && Licensed(models.Current.FindPage(pageName)?.Extension, TablePermission.Read);

    /// <summary>Permissions on a table by its physical name (<c>schema.table</c>), for rules written as text.</summary>
    public bool CanTable(string tableName, TablePermission permission) => permission == TablePermission.None || (!ReadOnly || permission == TablePermission.Read) && Effective.Can(tableName, permission)
        && Licensed(models.Current.Tables.FirstOrDefault(t => TableName(t) == tableName)?.Extension, permission);

    /// <summary>
    /// The license of the extension of an action or page; null if there is no licensing or a system process is acting,
    /// which does not need one (sync, copy company, the grace period).
    /// </summary>
    public ExtensionLicense? LicenseOf(ExtensionMetadata? extension)
        => entitlements is { IsEnabled: true } && extension is not null && user is not null
            && user.Principal.Identity?.AuthenticationType != SystemUser.AuthenticationType
                ? entitlements.Of(extension.Id)
                : null;

    /// <summary>Whether the acting user does not belong to the environment's organization (DF0330).</summary>
    private bool NotMember => user?.Principal.Identity?.IsAuthenticated == true && session is not null && membership?.IsMember(user.Principal, session.Current) == false;

    /// <summary>The licensing reason why something of the extension is not allowed, or null.</summary>
    private string? LicenseDenial(ExtensionMetadata? extension)
        => LicenseOf(extension) is { } license ? LicensingErrors.Explain(license, extension!.Name) : null;

    /// <summary>Without a seat, nothing; without a usable license, read only.</summary>
    private bool Licensed(ExtensionMetadata? extension, TablePermission permission)
        => LicenseOf(extension) is not { } license || license.HasSeat && (license.IsUsable || (permission & ~TablePermission.Read) == TablePermission.None);

    public void Require(Type entityType, TablePermission permission)
    {
        if (!Can(entityType, permission) && LicenseDenial(models.Current.FindTable(entityType)?.Extension) is { } licensing)
            throw new PermissionDeniedException(licensing);
        if (!Can(entityType, permission))
            throw new PermissionDeniedException(T("You do not have {0} permission on table '{1}'.", Describe(permission), Caption(entityType)));
    }

    public void RequireRun(Type pageType)
    {
        if (!CanRun(pageType) && NotMember)
            throw new PermissionDeniedException(T("You are not a member of the organization of this environment. ({0})", LicensingErrors.NotMember));
        if (!CanRun(pageType) && LicenseDenial(models.Current.FindPage(PageName(pageType))?.Extension) is { } licensing)
            throw new PermissionDeniedException(licensing);
        if (!CanRun(pageType))
            throw new PermissionDeniedException(T("You do not have permission to open page '{0}'.", models.Current.FindPage(pageType.FullName!)?.Caption ?? pageType.Name));
    }

    /// <summary>Name of a table in the permission sets: <c>schema.table</c>.</summary>
    public static string TableName(TableMetadata table) => $"{table.Schema}.{table.Name}";

    /// <summary>Name of a page in the permission sets: the full name of its type.</summary>
    public static string PageName(PageMetadata page) => page.Name;

    private string TableName(Type entityType) => models.Current.FindTable(entityType) is { } table ? TableName(table) : entityType.FullName!;

    private static string PageName(Type pageType) => pageType.FullName!;

    private string Caption(Type entityType) => models.Current.FindTable(entityType)?.Caption ?? entityType.Name;

    private static string Describe(TablePermission permission) => string.Join(", ", Enum.GetValues<TablePermission>()
        .Where(p => p is not (TablePermission.None or TablePermission.All) && permission.HasFlag(p))
        .Select(p => T(p.ToString().ToLowerInvariant())));
}
