using System.Globalization;
using Microsoft.EntityFrameworkCore;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Platform;
using DotFoundry.Runtime.RoleCenters;
using DotFoundry.Security.Model;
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

/// <summary>
/// The users of an environment: the members of its organization plus anyone else who has entered it (platform staff,
/// <see cref="EnvironmentUsers"/>), with their profile here and the roles they have in the environment. Adding one makes
/// them a member (and creates the user if it does not exist); removing one takes them out of the organization, not the
/// platform. With external organizations (Oidc with a claim) the list is
/// the provider's and only profile, language and region change; with external sign-in there are no passwords (DF0364).
/// </summary>
public sealed class PlatformUserSource(UserService users, SecurityDbContext db, RoleCenterService roleCenters, ICurrentUser me, SecurityHere here,
    OrganizationMembers members, RoleAssignments assignments, EnvironmentUsers entered, AccountRecovery recovery, AccountPasskeys passkeys) : AdministratorSource<PlatformUser>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformUser>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var organization = Here.Organization;
        var memberships = organization is null ? null : members.Of(organization).ToDictionary(m => m.UserId);
        var visitors = organization is null ? null : await entered.ListAsync(cancellationToken);
        var summaries = (await users.ListAsync(cancellationToken)).Where(u => memberships is null || memberships.ContainsKey(u.Id) || visitors!.Contains(u.Id));
        var cultures = await db.Users.AsNoTracking().Select(u => new { u.Id, u.Language, u.Region }).ToDictionaryAsync(u => u.Id, cancellationToken);
        var profiles = await roleCenters.ListUserProfilesAsync(cancellationToken);
        return [.. summaries.Select(u => new PlatformUser
        {
            SystemId = u.Id, Email = u.Email, DisplayName = u.DisplayName, UserCode = u.UserCode, Locked = u.Locked,
            Roles = Join(organization is null ? u.Roles : u.Roles.Union(assignments.RolesIn(u.Id, organization, Here.Environment.Name)).Order(StringComparer.Ordinal)),
            OrganizationRole = memberships?.GetValueOrDefault(u.Id)?.Role ?? OrganizationRole.Member,
            IsMember = memberships is null || memberships.ContainsKey(u.Id),
            SignsInExternally = Here.ExternalSignIn, ProfileCode = profiles.GetValueOrDefault(u.Id), Language = cultures.GetValueOrDefault(u.Id)?.Language, Region = cultures.GetValueOrDefault(u.Id)?.Region,
        })];
    }

    public override async Task<PlatformUser> InsertAsync(PlatformUser row, CancellationToken cancellationToken)
    {
        Here.RequireLocal();
        Here.RequireNoPassword(row.Password);
        var organization = Here.Organization ?? throw new PlatformException(T("Open the environment to add its users."));
        var existing = await users.FindByEmailAsync(row.Email);
        var id = existing?.Id ?? (await CreateAsync(users, recovery, me, row.Email, row.DisplayName, row.Password, row.UserCode, cancellationToken)).Id;
        if (!members.IsMember(id, organization))
            await members.SaveAsync(organization, id, OrganizationRole.Member, MemberSource.Local, cancellationToken);
        row.SystemId = id;
        await ApplyAsync(row, previous: null, cancellationToken);
        return await ReloadAsync(id, cancellationToken);
    }

    public override async Task<PlatformUser> ModifyAsync(PlatformUser row, CancellationToken cancellationToken)
    {
        var previous = (await ReadAsync(TableSourceQuery.All, cancellationToken)).FirstOrDefault(u => u.SystemId == row.SystemId)
            ?? throw new PlatformException(T("The user no longer exists."));
        // Name, code, password and blocked state belong to the person across the whole platform.
        if (row.DisplayName != previous.DisplayName || (row.UserCode ?? "") != (previous.UserCode ?? "") || !string.IsNullOrEmpty(row.Password) || row.Locked != previous.Locked)
        {
            Here.RequireNoPassword(row.Password);
            Here.RequireLocal();
            await RequirePersonAsync(row.SystemId);
            await users.UpdateAsync(row.SystemId, row.DisplayName, PlatformUserSource.Split(Join((await users.ListAsync(cancellationToken)).First(u => u.Id == row.SystemId).Roles)), row.UserCode ?? string.Empty);
            if (!string.IsNullOrEmpty(row.Password))
                await users.ResetPasswordAsync(row.SystemId, row.Password);
        }
        await ApplyAsync(row, previous, cancellationToken);
        return await ReloadAsync(row.SystemId, cancellationToken);
    }

    public override async Task DeleteAsync(PlatformUser row, CancellationToken cancellationToken)
    {
        Here.RequireLocal();
        if (Here.Organization is not { } organization)
        {
            Here.Scope.RequireStaff();
            await users.DeleteAsync(row.SystemId, me.UserId);
            await members.ForgetUserAsync(row.SystemId, cancellationToken);
            return;
        }
        if (members.IsMember(row.SystemId, organization))
        {
            OrganizationMemberSource.RequireAnotherOwner(members, organization, row.SystemId);
            await members.RemoveAsync(organization, row.SystemId, cancellationToken);
            await assignments.ForgetMemberAsync(row.SystemId, organization, cancellationToken);
        }
        await roleCenters.ForgetUserAsync(row.SystemId, cancellationToken);
        await entered.ForgetAsync(row.SystemId, cancellationToken);
    }

    /// <summary>"Send password reset link": the acting user must be able to change that person.</summary>
    public async Task SendResetLinkAsync(Guid userId, CancellationToken cancellationToken)
    {
        Here.RequireLocal();
        await RequirePersonAsync(userId);
        await recovery.SendResetLinkAsync(userId, cancellationToken);
    }

    /// <summary>"Remove all passkeys" (a lost device): the acting user must be able to change that person.</summary>
    public async Task<int> RemovePasskeysAsync(Guid userId)
    {
        await RequirePersonAsync(userId);
        return await passkeys.RemoveAllAsync(await users.FindAsync(userId) ?? throw new PlatformException(T("The user no longer exists.")));
    }

    /// <summary>
    /// Creates a local user; without a password and with the instance email, the person gets a welcome link to choose it.
    /// </summary>
    internal static async Task<Model.AppUser> CreateAsync(UserService users, AccountRecovery recovery, ICurrentUser me, string email, string displayName, string? password,
        string? userCode, CancellationToken cancellationToken)
    {
        var created = await users.CreateAsync(email, displayName, string.IsNullOrEmpty(password) ? null : password, [], userCode);
        if (string.IsNullOrEmpty(password))
            await recovery.SendWelcomeAsync(created, me.DisplayName, cancellationToken);
        return created;
    }

    /// <summary>
    /// Whether the acting user can change the person's platform-wide data: staff, except a technician acting on another
    /// staff member; an owner, only if the person belongs to no organization the owner does not administer.
    /// </summary>
    private async Task RequirePersonAsync(Guid userId)
    {
        var scope = Here.Scope;
        var target = (await users.ListAsync()).FirstOrDefault(u => u.Id == userId);
        if (target is not null && target.Roles.Any(r => SecurityDefaults.StaffRoles.Contains(r)) && scope.Level != AdminCenterLevel.Super)
            throw new PermissionDeniedException(T("Only a super administrator manages super administrators and technicians. ({0})", AdminCenterErrors.StaffOnlyBySuper));
        if (!scope.IsStaff && members.OrganizationsOf(userId).Any(m => !scope.Covers(m.CustomerCode)))
            throw new PermissionDeniedException(T("This person also belongs to organizations you do not manage: only platform staff can change their name, code, password or lock. ({0})", AdminCenterErrors.NotYourOrganization));
    }

    /// <summary>
    /// What <see cref="UserService.UpdateAsync"/> does not save: blocked state, language, region and profile, if
    /// changed.
    /// </summary>
    private async Task ApplyAsync(PlatformUser row, PlatformUser? previous, CancellationToken cancellationToken)
    {
        if (row.Locked != (previous?.Locked ?? false))
            await users.SetLockedAsync(row.SystemId, row.Locked);
        if (Blank(row.Language) != Blank(previous?.Language) || Blank(row.Region) != Blank(previous?.Region))
            await users.SetCultureAsync(row.SystemId, Blank(row.Language), Blank(row.Region));
        if (Blank(row.ProfileCode) != Blank(previous?.ProfileCode))
            await roleCenters.SetUserProfileAsync(row.SystemId, Blank(row.ProfileCode), cancellationToken);
    }

    private async Task<PlatformUser> ReloadAsync(Guid id, CancellationToken cancellationToken)
        => (await ReadAsync(TableSourceQuery.All, cancellationToken)).First(u => u.SystemId == id);

    internal static IReadOnlyList<string> Split(string names) => names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// A user's roles in the environment: those assigned only here and those of their whole organization. Platform roles
/// (Administrator, Technician) are not shown or assigned here: they belong to the admin center.
/// </summary>
public sealed class PlatformUserRoleSource(RoleAssignments assignments, OrganizationMembers members, RoleService roles, SecurityHere here) : AdministratorSource<PlatformUserRole>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Delete;

    public override Task<IReadOnlyList<PlatformUserRole>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        if (Here.Organization is not { } organization)
            return Task.FromResult<IReadOnlyList<PlatformUserRole>>([]);
        var environment = Here.Environment.Name;
        IReadOnlyList<PlatformUserRole> rows =
        [
            .. assignments.All
                .Where(a => a.AppliesTo(organization, environment))
                .Where(a => !query.TryGet<Guid>(nameof(PlatformUserRole.UserId), out var userId) || a.UserId == userId)
                .Select(a => new PlatformUserRole { UserId = a.UserId, RoleName = a.RoleName, Scope = a.EnvironmentName is null ? RoleScope.Organization : RoleScope.Environment }),
        ];
        return Task.FromResult(rows);
    }

    public override async Task<PlatformUserRole> InsertAsync(PlatformUserRole row, CancellationToken cancellationToken)
    {
        var organization = Here.Organization ?? throw new PlatformException(T("Open the environment to assign its roles."));
        if (!members.IsMember(row.UserId, organization))
            throw new PlatformException(T("The user is not a member of organization '{0}'.", organization));
        var role = (await roles.ListAsync(cancellationToken)).FirstOrDefault(r => r.Name == row.RoleName)
            ?? throw new FieldValidationException(nameof(PlatformUserRole.RoleName), T("'{0}' does not exist in {1}.", row.RoleName, T("Roles")));
        if (!Here.Sees(role.CustomerCode))
            throw new PermissionDeniedException(T("The role {0} belongs to another organization. ({1})", role.Name, AdminCenterErrors.NotYourOrganization));
        await assignments.AddAsync(row.UserId, row.RoleName, organization, row.Scope == RoleScope.Environment ? Here.Environment.Name : null, cancellationToken);
        return row;
    }

    public override Task DeleteAsync(PlatformUserRole row, CancellationToken cancellationToken)
        => Here.Organization is { } organization
            ? assignments.RemoveAsync(row.UserId, row.RoleName, organization, row.Scope == RoleScope.Environment ? Here.Environment.Name : null, cancellationToken)
            : Task.CompletedTask;
}

/// <summary>
/// The roles: shared ones and the organization's; shared items can only be changed by platform staff.
/// </summary>
public sealed class PlatformRoleSource(RoleService roles, PermissionSetService sets, SecurityHere here) : AdministratorSource<PlatformRole>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformRole>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => [.. (await roles.ListAsync(cancellationToken)).Where(r => Here.Sees(r.CustomerCode)).Select(r => new PlatformRole
        {
            Name = r.Name, Description = r.Description, IsSystem = r.IsSystem, CustomerCode = r.CustomerCode, Users = r.Users, Clients = r.Clients, PermissionSets = Join(r.PermissionSets),
        })];

    public override async Task<PlatformRole> InsertAsync(PlatformRole row, CancellationToken cancellationToken)
    {
        var owner = Here.OwnerForNew(row.CustomerCode);
        await roles.SaveAsync(null, row.Name, row.Description, [], cancellationToken, owner);
        return await ReloadAsync(row.Name.Trim(), cancellationToken);
    }

    public override async Task<PlatformRole> ModifyAsync(PlatformRole row, CancellationToken cancellationToken)
    {
        var role = await PlatformRoleSets.FindAsync(roles, row.Name, cancellationToken);
        Here.RequireEdit(role.IsSystem ? null : role.CustomerCode);
        await roles.SaveAsync(role.Id, row.Name, row.Description, await PlatformRoleSets.IdsAsync(sets, role.PermissionSets, cancellationToken), cancellationToken);
        return await ReloadAsync(row.Name, cancellationToken);
    }

    public override async Task DeleteAsync(PlatformRole row, CancellationToken cancellationToken)
    {
        var role = await PlatformRoleSets.FindAsync(roles, row.Name, cancellationToken);
        Here.RequireEdit(role.IsSystem ? null : role.CustomerCode);
        await roles.DeleteAsync(role.Id, cancellationToken);
    }

    private async Task<PlatformRole> ReloadAsync(string name, CancellationToken cancellationToken)
        => (await ReadAsync(TableSourceQuery.All, cancellationToken)).First(r => r.Name == name);
}

/// <summary>
/// The sets of each role; adding or removing one saves the role. An organization's role only takes shared sets or its
/// own.
/// </summary>
public sealed class PlatformRolePermissionSetSource(RoleService roles, PermissionSetService sets, SecurityHere here) : AdministratorSource<PlatformRolePermissionSet>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformRolePermissionSet>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var list = (await roles.ListAsync(cancellationToken)).Where(r => Here.Sees(r.CustomerCode)).ToList();
        if (query.TryGet<string>(nameof(PlatformRolePermissionSet.RoleName), out var name))
            list = [.. list.Where(r => r.Name == name)];
        return [.. list.SelectMany(r => r.PermissionSets.Select(code => new PlatformRolePermissionSet { RoleName = r.Name, PermissionSetCode = code }))];
    }

    public override async Task<PlatformRolePermissionSet> InsertAsync(PlatformRolePermissionSet row, CancellationToken cancellationToken)
    {
        var role = await PlatformRoleSets.FindAsync(roles, row.RoleName, cancellationToken);
        Here.RequireEdit(role.IsSystem ? null : role.CustomerCode);
        var code = row.PermissionSetCode.Trim().ToUpperInvariant();
        if (role.PermissionSets.Contains(code, StringComparer.Ordinal))
            throw new PlatformException(T("The role already includes the permission set {0}.", code));
        var set = await PermissionEntries.FindAsync(sets, code, cancellationToken);
        if (set.CustomerCode is { } owner && !string.Equals(owner, role.CustomerCode, StringComparison.OrdinalIgnoreCase))
            throw new PermissionDeniedException(T("The permission set {0} belongs to another organization. ({1})", code, AdminCenterErrors.NotYourOrganization));
        await roles.SaveAsync(role.Id, role.Name, role.Description, await PlatformRoleSets.IdsAsync(sets, [.. role.PermissionSets, code], cancellationToken), cancellationToken);
        row.PermissionSetCode = code;
        return row;
    }

    public override async Task DeleteAsync(PlatformRolePermissionSet row, CancellationToken cancellationToken)
    {
        var role = await PlatformRoleSets.FindAsync(roles, row.RoleName, cancellationToken);
        Here.RequireEdit(role.IsSystem ? null : role.CustomerCode);
        await roles.SaveAsync(role.Id, role.Name, role.Description,
            await PlatformRoleSets.IdsAsync(sets, [.. role.PermissionSets.Where(c => c != row.PermissionSetCode)], cancellationToken), cancellationToken);
    }
}

internal static class PlatformRoleSets
{
    public static async Task<RoleSummary> FindAsync(RoleService roles, string name, CancellationToken cancellationToken)
        => (await roles.ListAsync(cancellationToken)).FirstOrDefault(r => r.Name == name) ?? throw new PlatformException(T("The role no longer exists."));

    /// <summary>The set ids by code; a code that does not exist is a field error.</summary>
    public static async Task<IReadOnlyCollection<Guid>> IdsAsync(PermissionSetService sets, IEnumerable<string> codes, CancellationToken cancellationToken)
    {
        var all = (await sets.ListAsync(cancellationToken)).ToDictionary(s => s.Code, s => s.Id, StringComparer.Ordinal);
        return [.. codes.Select(code => all.TryGetValue(code, out var id) ? id
            : throw new FieldValidationException(nameof(PlatformRolePermissionSet.PermissionSetCode), T("'{0}' does not exist in {1}.", code, T("Permission sets"))))];
    }
}

/// <summary>The shared permission sets and the organization's (system sets are read-only).</summary>
public sealed class PlatformPermissionSetSource(PermissionSetService sets, SecurityHere here) : AdministratorSource<PlatformPermissionSet>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformPermissionSet>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => [.. (await sets.ListAsync(cancellationToken)).Where(s => Here.Sees(s.CustomerCode))
            .Select(s => new PlatformPermissionSet { Code = s.Code, Name = s.Name, IsSystem = s.IsSystem, CustomerCode = s.CustomerCode, Entries = s.Entries.Count })];

    public override async Task<PlatformPermissionSet> InsertAsync(PlatformPermissionSet row, CancellationToken cancellationToken)
    {
        var owner = Here.OwnerForNew(row.CustomerCode);
        var saved = await sets.SaveAsync(null, row.Code, string.IsNullOrWhiteSpace(row.Name) ? row.Code : row.Name, [], cancellationToken, owner);
        return new PlatformPermissionSet { Code = saved.Code, Name = saved.Name, CustomerCode = saved.CustomerCode };
    }

    public override async Task<PlatformPermissionSet> ModifyAsync(PlatformPermissionSet row, CancellationToken cancellationToken)
    {
        var set = await PermissionEntries.FindAsync(sets, row.Code, cancellationToken);
        Here.RequireEdit(set.CustomerCode);
        await sets.SaveAsync(set.Id, set.Code, row.Name, PermissionEntries.Inputs(set.Entries), cancellationToken);
        row.CustomerCode = set.CustomerCode;
        return row;
    }

    public override async Task DeleteAsync(PlatformPermissionSet row, CancellationToken cancellationToken)
    {
        var set = await PermissionEntries.FindAsync(sets, row.Code, cancellationToken);
        Here.RequireEdit(set.CustomerCode);
        await sets.DeleteAsync(set.Id, cancellationToken);
    }
}

/// <summary>The permission set lines; every change saves all of the set's lines again.</summary>
public sealed class PlatformPermissionEntrySource(PermissionSetService sets, SecurityHere here) : AdministratorSource<PlatformPermissionEntry>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformPermissionEntry>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var list = (await sets.ListAsync(cancellationToken)).Where(s => Here.Sees(s.CustomerCode)).ToList();
        if (query.TryGet<string>(nameof(PlatformPermissionEntry.SetCode), out var code))
            list = [.. list.Where(s => s.Code == code)];
        return [.. list.SelectMany(s => s.Entries.Select(e => new PlatformPermissionEntry
        {
            SetCode = s.Code, ObjectType = e.ObjectType, ObjectName = e.ObjectName, SystemSet = s.IsSystem,
            Read = e.Read, Insert = e.Insert, Modify = e.Modify, Delete = e.Delete, Execute = e.Execute, Indirect = e.Indirect,
        }))];
    }

    public override Task<PlatformPermissionEntry> InsertAsync(PlatformPermissionEntry row, CancellationToken cancellationToken)
        => SaveAsync(row, replace: false, cancellationToken);

    public override Task<PlatformPermissionEntry> ModifyAsync(PlatformPermissionEntry row, CancellationToken cancellationToken)
        => SaveAsync(row, replace: true, cancellationToken);

    public override async Task DeleteAsync(PlatformPermissionEntry row, CancellationToken cancellationToken)
    {
        var set = await PermissionEntries.FindAsync(sets, row.SetCode, cancellationToken);
        Here.RequireEdit(set.CustomerCode);
        await sets.SaveAsync(set.Id, set.Code, set.Name, PermissionEntries.Inputs(set.Entries.Where(e => !Same(e, row))), cancellationToken);
    }

    private async Task<PlatformPermissionEntry> SaveAsync(PlatformPermissionEntry row, bool replace, CancellationToken cancellationToken)
    {
        row.ObjectName = row.ObjectName.Trim();
        if (row.ObjectName.Length == 0)
            throw new FieldValidationException(nameof(PlatformPermissionEntry.ObjectName), T("{0} must have a value.", T("Object")));
        var set = await PermissionEntries.FindAsync(sets, row.SetCode, cancellationToken);
        Here.RequireEdit(set.CustomerCode);
        if (!replace && set.Entries.Any(e => Same(e, row)))
            throw new PlatformException(T("The permission set already has a line for {0}.", row.ObjectName));
        var entries = PermissionEntries.Inputs(set.Entries.Where(e => !Same(e, row))).ToList();
        entries.Add(new PermissionEntryInput(row.ObjectType, row.ObjectName, row.Read, row.Insert, row.Modify, row.Delete, row.Execute) { Indirect = row.Indirect });
        await sets.SaveAsync(set.Id, set.Code, set.Name, entries, cancellationToken);
        // What the service stores: a table has no "execute" and a page has only "execute".
        var table = row.ObjectType == PermissionObjectType.Table;
        row.Read &= table; row.Insert &= table; row.Modify &= table; row.Delete &= table; row.Execute &= !table;
        if (!table) row.Indirect = TablePermission.None;
        return row;
    }

    private static bool Same(PermissionSetEntry entry, PlatformPermissionEntry row)
        => entry.ObjectType == row.ObjectType && string.Equals(entry.ObjectName, row.ObjectName, StringComparison.Ordinal);
}

internal static class PermissionEntries
{
    public static async Task<PermissionSet> FindAsync(PermissionSetService sets, string code, CancellationToken cancellationToken)
        => (await sets.ListAsync(cancellationToken)).FirstOrDefault(s => s.Code == code) ?? throw new PlatformException(T("The permission set no longer exists."));

    public static IReadOnlyList<PermissionEntryInput> Inputs(IEnumerable<PermissionSetEntry> entries)
        => [.. entries.Select(e => new PermissionEntryInput(e.ObjectType, e.ObjectName, e.Read, e.Insert, e.Modify, e.Delete, e.Execute) { Indirect = e.Indirect })];
}

/// <summary>
/// The tables, pages and reports of the environment's model, with the name permissions use, plus the <c>*</c> wildcard of each type.
/// </summary>
public sealed class PlatformObjectSource(IMetadataModelProvider models, SecurityHere here) : AdministratorSource<PlatformObject>(here)
{
    public override Task<IReadOnlyList<PlatformObject>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var model = models.Current;
        IReadOnlyList<PlatformObject> rows =
        [
            .. Enum.GetValues<PermissionObjectType>().Select(type => new PlatformObject { ObjectName = SecurityDefaults.AnyObject, ObjectType = type, Caption = T("All objects of the line's type") }),
            .. model.Tables.Select(t => new PlatformObject { ObjectName = PrincipalPermissions.TableName(t), ObjectType = PermissionObjectType.Table, Caption = t.Caption, ExtensionName = t.Extension.Name }),
            .. model.Pages.Select(p => new PlatformObject { ObjectName = PrincipalPermissions.PageName(p), ObjectType = PermissionObjectType.Page, Caption = p.Caption, ExtensionName = p.Extension.Name }),
            .. model.Reports.Select(r => new PlatformObject { ObjectName = r.ClrType.FullName!, ObjectType = PermissionObjectType.Report, Caption = r.Caption, ExtensionName = r.Extension.Name }),
        ];
        return Task.FromResult<IReadOnlyList<PlatformObject>>([.. rows.DistinctBy(r => (r.ObjectType, r.ObjectName))]);
    }
}

/// <summary>
/// The API clients in the admin center: those of their organizations for an owner, all of them for platform staff. An
/// organization's client only gets into that organization's environments. Creating one returns its secret in the row
/// (only that once).
/// </summary>
public sealed class PlatformApiClientSource(ApiClientService clients, RoleService roles, SecurityHere here, EnvironmentRegistry registry, ICurrentUser me,
    TimeProvider time) : AdministratorSource<PlatformApiClient>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformApiClient>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var credentials = (await clients.AllCredentialsAsync(cancellationToken)).Where(c => c.IsActive(now)).ToLookup(c => c.ApplicationId);
        return [.. (await clients.ListAsync(cancellationToken)).Where(c => Here.Scope.IsStaff || c.Organization is { } o && Here.Scope.Covers(o)).Select(c => new PlatformApiClient
        {
            SystemId = c.Id, ClientId = c.ClientId, DisplayName = c.DisplayName, Roles = Join(c.Roles), Environments = string.Join(',', c.Environments), CustomerCode = c.Organization,
            ActiveCredentials = credentials[c.Id].Count(),
            ExpiringSoon = credentials[c.Id].Any(k => k.ExpiresAt is { } expires && expires - now <= ApiClientService.ExpiryNotice),
        })];
    }

    public override async Task<PlatformApiClient> InsertAsync(PlatformApiClient row, CancellationToken cancellationToken)
    {
        var organization = Here.OwnerForNew(row.CustomerCode);
        var credentials = await clients.CreateAsync(row.DisplayName, [], Environments(row.Environments, organization), cancellationToken, organization, ApiClientActions.Who(me));
        var created = await ReloadAsync(credentials.Id, cancellationToken);
        created.Secret = credentials.Secret;
        return created;
    }

    public override async Task<PlatformApiClient> ModifyAsync(PlatformApiClient row, CancellationToken cancellationToken)
    {
        var current = await ReloadAsync(row.SystemId, cancellationToken);
        Here.RequireEdit(current.CustomerCode);
        var organization = Blank(row.CustomerCode);
        if (!string.Equals(organization, current.CustomerCode, StringComparison.OrdinalIgnoreCase))
            Here.RequireEdit(organization);
        await clients.UpdateAsync(row.SystemId, row.DisplayName, await ApiClientRoles.IdsAsync(roles, PlatformUserSource.Split(current.Roles), cancellationToken),
            Environments(row.Environments, organization), cancellationToken, organization, setOrganization: true);
        var saved = await ReloadAsync(row.SystemId, cancellationToken);
        // The newly created secret stays visible while the card stays open.
        saved.Secret = row.Secret;
        return saved;
    }

    public override async Task DeleteAsync(PlatformApiClient row, CancellationToken cancellationToken)
    {
        Here.RequireEdit((await ReloadAsync(row.SystemId, cancellationToken)).CustomerCode);
        await clients.DeleteAsync(row.SystemId, cancellationToken);
    }

    private async Task<PlatformApiClient> ReloadAsync(Guid id, CancellationToken cancellationToken)
        => (await ReadAsync(TableSourceQuery.All, cancellationToken)).FirstOrDefault(c => c.SystemId == id) ?? throw new PlatformException(T("The client no longer exists."));

    /// <summary>
    /// The environments in the list (<c>organization/environment</c>); with an organization, only its own (DF0357).
    /// </summary>
    private IReadOnlyCollection<string> Environments(string? text, string? organization)
    {
        var list = (text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var entry in list)
        {
            var parts = entry.Split('/', 2);
            var customer = parts.Length == 2 ? parts[0] : registry.Find(entry)?.CustomerCode;
            if (organization is not null && !string.Equals(customer, organization, StringComparison.OrdinalIgnoreCase))
                throw new FieldValidationException(nameof(PlatformApiClient.Environments),
                    T("'{0}' is not an environment of organization '{1}'. ({2})", entry, organization, AdminCenterErrors.ClientEnvironment));
        }
        return list;
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
}

/// <summary>
/// The roles of each API client: shared or its organization's; platform roles can only be assigned by platform staff.
/// </summary>
public sealed class PlatformApiClientRoleSource(ApiClientService clients, RoleService roles, SecurityHere here) : AdministratorSource<PlatformApiClientRole>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformApiClientRole>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var list = (await clients.ListAsync(cancellationToken)).Where(c => Here.Scope.IsStaff || c.Organization is { } o && Here.Scope.Covers(o)).ToList();
        if (query.TryGet<Guid>(nameof(PlatformApiClientRole.ClientId), out var id))
            list = [.. list.Where(c => c.Id == id)];
        return [.. list.SelectMany(c => c.Roles.Select(role => new PlatformApiClientRole { ClientId = c.Id, RoleName = role }))];
    }

    public override async Task<PlatformApiClientRole> InsertAsync(PlatformApiClientRole row, CancellationToken cancellationToken)
    {
        var client = await FindAsync(row.ClientId, cancellationToken);
        Here.RequireEdit(client.Organization);
        if (client.Roles.Contains(row.RoleName, StringComparer.Ordinal))
            throw new PlatformException(T("The client already has the role {0}.", row.RoleName));
        if (SecurityDefaults.PlatformRoles.Contains(row.RoleName, StringComparer.OrdinalIgnoreCase) && (client.Organization is not null || !Here.Scope.IsStaff))
            throw new PermissionDeniedException(T("The role {0} belongs to the platform: it cannot be assigned in an organization or an environment. ({1})", row.RoleName, AdminCenterErrors.PlatformRole));
        var role = (await roles.ListAsync(cancellationToken)).FirstOrDefault(r => r.Name == row.RoleName);
        if (role?.CustomerCode is { } owner && !string.Equals(owner, client.Organization, StringComparison.OrdinalIgnoreCase))
            throw new PermissionDeniedException(T("The role {0} belongs to another organization. ({1})", row.RoleName, AdminCenterErrors.NotYourOrganization));
        await clients.UpdateAsync(client.Id, client.DisplayName, await ApiClientRoles.IdsAsync(roles, [.. client.Roles, row.RoleName], cancellationToken), client.Environments, cancellationToken);
        return row;
    }

    public override async Task DeleteAsync(PlatformApiClientRole row, CancellationToken cancellationToken)
    {
        var client = await FindAsync(row.ClientId, cancellationToken);
        Here.RequireEdit(client.Organization);
        await clients.UpdateAsync(client.Id, client.DisplayName, await ApiClientRoles.IdsAsync(roles, client.Roles.Where(r => r != row.RoleName), cancellationToken), client.Environments, cancellationToken);
    }

    private async Task<ApiClientSummary> FindAsync(Guid id, CancellationToken cancellationToken)
        => (await clients.ListAsync(cancellationToken)).FirstOrDefault(c => c.Id == id) ?? throw new PlatformException(T("The client no longer exists."));
}

/// <summary>
/// The credentials of the API clients the admin center shows to whoever opens it: the name can be changed; "New
/// credential" on the client and "Revoke" on the row do the rest.
/// </summary>
public sealed class PlatformApiClientCredentialSource(ApiClientService clients, SecurityHere here, TimeProvider time) : AdministratorSource<PlatformApiClientCredential>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Modify;

    public override async Task<IReadOnlyList<PlatformApiClientCredential>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var visible = (await clients.ListAsync(cancellationToken)).Where(c => Here.Scope.IsStaff || c.Organization is { } o && Here.Scope.Covers(o)).Select(c => c.Id).ToHashSet();
        if (query.TryGet<Guid>(nameof(PlatformApiClientCredential.ClientId), out var id))
            visible.IntersectWith([id]);
        var now = time.GetUtcNow();
        return [.. (await clients.AllCredentialsAsync(cancellationToken)).Where(c => visible.Contains(c.ApplicationId)).Select(c => Row(c, now))];
    }

    public override async Task<PlatformApiClientCredential> ModifyAsync(PlatformApiClientCredential row, CancellationToken cancellationToken)
    {
        await RequireEditAsync(clients, Here, row.ClientId, cancellationToken);
        await clients.RenameCredentialAsync(row.ClientId, row.SystemId, row.Name, cancellationToken);
        return (await ReadAsync(TableSourceQuery.All, cancellationToken)).First(c => c.SystemId == row.SystemId);
    }

    /// <summary>Only whoever can edit the client changes its credentials.</summary>
    internal static async Task<ApiClientSummary> RequireEditAsync(ApiClientService clients, SecurityHere here, Guid clientId, CancellationToken cancellationToken)
    {
        var client = (await clients.ListAsync(cancellationToken)).FirstOrDefault(c => c.Id == clientId) ?? throw new PlatformException(T("The client no longer exists."));
        here.RequireEdit(client.Organization);
        return client;
    }

    private static PlatformApiClientCredential Row(Model.ApiClientCredential credential, DateTimeOffset now) => new()
    {
        SystemId = credential.Id, ClientId = credential.ApplicationId, Name = credential.Name, CreatedAt = credential.CreatedAt, CreatedBy = credential.CreatedBy,
        ExpiresAt = credential.ExpiresAt, LastUsedAt = credential.LastUsedAt, RevokedAt = credential.RevokedAt,
        Status = credential.RevokedAt is not null ? ApiCredentialStatus.Revoked
            : !credential.IsActive(now) ? ApiCredentialStatus.Expired
            : credential.ExpiresAt is { } expires && expires - now <= ApiClientService.ExpiryNotice ? ApiCredentialStatus.ExpiringSoon
            : ApiCredentialStatus.Active,
    };
}

internal static class ApiClientRoles
{
    /// <summary>The role ids by name; a name that does not exist is a field error.</summary>
    public static async Task<IReadOnlyCollection<Guid>> IdsAsync(RoleService roles, IEnumerable<string> names, CancellationToken cancellationToken)
    {
        var all = (await roles.AllAsync(cancellationToken)).ToDictionary(r => r.Name!, r => r.Id, StringComparer.Ordinal);
        return [.. names.Select(name => all.TryGetValue(name, out var id) ? id
            : throw new FieldValidationException(nameof(PlatformApiClientRole.RoleName), T("'{0}' does not exist in {1}.", name, T("Roles"))))];
    }
}

/// <summary>
/// The members of the organizations in the admin center. An owner manages those of their organizations; platform
/// staff, all of them. Adding someone by email creates the user if it does not exist; making them an owner gives them
/// SUPER in the organization's environments (it can be removed inside each one). There is always an owner left. When
/// organizations come from the identity provider, the list is the provider's and cannot be changed here (DF0354).
/// </summary>
public sealed class OrganizationMemberSource(OrganizationMembers members, UserService users, RoleAssignments assignments, ControlPlaneService control, SecurityHere here,
    AccountRecovery recovery, ICurrentUser me)
    : TableSource<OrganizationMember>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override bool CanAccess(ICurrentUser user) => here.Scope.IsAllowed;

    public override async Task<IReadOnlyList<OrganizationMember>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var people = (await users.ListAsync(cancellationToken)).ToDictionary(u => u.Id);
        return [.. members.All
            .Where(m => here.Scope.Covers(m.CustomerCode))
            .Where(m => !query.TryGet<string>(nameof(OrganizationMember.CustomerCode), out var customer) || string.Equals(m.CustomerCode, customer, StringComparison.OrdinalIgnoreCase))
            .Select(m => new OrganizationMember
            {
                CustomerCode = m.CustomerCode, UserId = m.UserId, Role = m.Role, Source = m.Source, SignsInExternally = here.ExternalSignIn,
                Email = people.GetValueOrDefault(m.UserId)?.Email ?? m.UserId.ToString(), DisplayName = people.GetValueOrDefault(m.UserId)?.DisplayName ?? string.Empty,
            })];
    }

    public override async Task<OrganizationMember> InsertAsync(OrganizationMember row, CancellationToken cancellationToken)
    {
        here.RequireLocal();
        here.RequireNoPassword(row.Password);
        var organization = here.OwnerForNew(row.CustomerCode) ?? throw new FieldValidationException(nameof(OrganizationMember.CustomerCode), T("Choose the organization."));
        if (string.IsNullOrWhiteSpace(row.Email))
            throw new FieldValidationException(nameof(OrganizationMember.Email), T("{0} must have a value.", T("E-mail")));
        var user = await users.FindByEmailAsync(row.Email)
            ?? await PlatformUserSource.CreateAsync(users, recovery, me, row.Email, string.IsNullOrWhiteSpace(row.DisplayName) ? row.Email : row.DisplayName, row.Password, null, cancellationToken);
        if (members.IsMember(user.Id, organization))
            throw new PlatformException(T("{0} is already a member of organization '{1}'.", row.Email.Trim(), organization));
        await members.SaveAsync(organization, user.Id, row.Role, MemberSource.Local, cancellationToken);
        if (row.Role == OrganizationRole.Owner)
            await GrantAsync(user.Id, organization, cancellationToken);
        return await ReloadAsync(organization, user.Id, cancellationToken);
    }

    public override async Task<OrganizationMember> ModifyAsync(OrganizationMember row, CancellationToken cancellationToken)
    {
        here.RequireLocal();
        here.Scope.Require(row.CustomerCode);
        var current = members.Of(row.CustomerCode).FirstOrDefault(m => m.UserId == row.UserId) ?? throw new PlatformException(T("The member no longer exists."));
        if (current.Role == OrganizationRole.Owner && row.Role != OrganizationRole.Owner)
            RequireAnotherOwner(members, row.CustomerCode, row.UserId);
        await members.SaveAsync(current.CustomerCode, row.UserId, row.Role, MemberSource.Local, cancellationToken);
        if (row.Role == OrganizationRole.Owner && current.Role != OrganizationRole.Owner)
            await GrantAsync(row.UserId, current.CustomerCode, cancellationToken);
        return await ReloadAsync(current.CustomerCode, row.UserId, cancellationToken);
    }

    public override async Task DeleteAsync(OrganizationMember row, CancellationToken cancellationToken)
    {
        here.RequireLocal();
        here.Scope.Require(row.CustomerCode);
        RequireAnotherOwner(members, row.CustomerCode, row.UserId);
        await members.RemoveAsync(row.CustomerCode, row.UserId, cancellationToken);
        await assignments.ForgetMemberAsync(row.UserId, row.CustomerCode, cancellationToken);
    }

    /// <summary>Throws if the user is the organization's last owner (DF0353).</summary>
    internal static void RequireAnotherOwner(OrganizationMembers members, string customerCode, Guid userId)
    {
        var owners = members.Of(customerCode).Where(m => m.Role == OrganizationRole.Owner).ToList();
        if (owners.Count == 1 && owners[0].UserId == userId)
            throw new PlatformException(T("Organization '{0}' would be left without an owner: make someone else owner first. ({1})", customerCode, AdminCenterErrors.LastOwner));
    }

    /// <summary>The owner's default SUPER in the organization's environments.</summary>
    private async Task GrantAsync(Guid userId, string organization, CancellationToken cancellationToken)
    {
        var environments = (await control.ListEnvironmentsAsync(cancellationToken)).Where(e => string.Equals(e.Environment.CustomerCode, organization, StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Environment.Name);
        await assignments.GrantOwnerDefaultsAsync(userId, organization, environments, cancellationToken);
    }

    private async Task<OrganizationMember> ReloadAsync(string organization, Guid userId, CancellationToken cancellationToken)
        => (await ReadAsync(TableSourceQuery.All, cancellationToken)).First(m => m.CustomerCode == organization && m.UserId == userId);
}

/// <summary>
/// All platform users in the admin center, for platform staff only: a technician cannot change or delete super
/// administrators or technicians (DF0352).
/// </summary>
public sealed class CenterUserSource(UserService users, OrganizationMembers members, ICurrentUser me, SecurityHere here, AccountRecovery recovery, AccountPasskeys passkeys) : TableSource<CenterUser>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override bool CanAccess(ICurrentUser user) => here.Scope.IsStaff;

    public override async Task<IReadOnlyList<CenterUser>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var external = await users.ExternalIdsAsync(cancellationToken);
        return [.. (await users.ListAsync(cancellationToken)).Select(u => new CenterUser
        {
            SystemId = u.Id, Email = u.Email, DisplayName = u.DisplayName, UserCode = u.UserCode, Locked = u.Locked, PlatformRoles = string.Join(", ", u.Roles),
            Organizations = string.Join(", ", members.OrganizationsOf(u.Id).Select(m => m.Role == OrganizationRole.Owner ? $"{m.CustomerCode} ({T("owner")})" : m.CustomerCode)),
            External = external.Contains(u.Id), SignsInExternally = here.ExternalSignIn,
        })];
    }

    public override async Task<CenterUser> InsertAsync(CenterUser row, CancellationToken cancellationToken)
    {
        here.Scope.RequireStaff();
        here.RequireLocal();
        here.RequireNoPassword(row.Password);
        var created = await PlatformUserSource.CreateAsync(users, recovery, me, row.Email, row.DisplayName, row.Password, row.UserCode, cancellationToken);
        if (row.Locked)
            await users.SetLockedAsync(created.Id, true);
        return await ReloadAsync(created.Id, cancellationToken);
    }

    public override async Task<CenterUser> ModifyAsync(CenterUser row, CancellationToken cancellationToken)
    {
        var current = await RequireManageableAsync(row.SystemId, cancellationToken);
        if (row.DisplayName != current.DisplayName || (row.UserCode ?? "") != (current.UserCode ?? ""))
            await users.UpdateAsync(row.SystemId, row.DisplayName, PlatformUserSource.Split(current.PlatformRoles), row.UserCode ?? string.Empty);
        if (!string.IsNullOrEmpty(row.Password))
        {
            here.RequireNoPassword(row.Password);
            await users.ResetPasswordAsync(row.SystemId, row.Password);
        }
        if (row.Locked != current.Locked)
            await users.SetLockedAsync(row.SystemId, row.Locked);
        return await ReloadAsync(row.SystemId, cancellationToken);
    }

    public override async Task DeleteAsync(CenterUser row, CancellationToken cancellationToken)
    {
        await RequireManageableAsync(row.SystemId, cancellationToken);
        foreach (var membership in members.OrganizationsOf(row.SystemId).Where(m => m.Role == OrganizationRole.Owner))
            OrganizationMemberSource.RequireAnotherOwner(members, membership.CustomerCode, row.SystemId);
        await users.DeleteAsync(row.SystemId, me.UserId);
        await members.ForgetUserAsync(row.SystemId, cancellationToken);
    }

    /// <summary>
    /// Removes the link between the user and their external identity ("Unlink sign-in" action, platform staff only).
    /// </summary>
    public async Task UnlinkAsync(Guid id, CancellationToken cancellationToken)
    {
        await RequireManageableAsync(id, cancellationToken);
        await users.UnlinkExternalAsync(id);
    }

    /// <summary>"Send password reset link" (platform staff only).</summary>
    public async Task SendResetLinkAsync(Guid id, CancellationToken cancellationToken)
    {
        await RequireManageableAsync(id, cancellationToken);
        here.RequireLocal();
        await recovery.SendResetLinkAsync(id, cancellationToken);
    }

    /// <summary>"Remove all passkeys" (platform staff only).</summary>
    public async Task<int> RemovePasskeysAsync(Guid id, CancellationToken cancellationToken)
    {
        await RequireManageableAsync(id, cancellationToken);
        return await passkeys.RemoveAllAsync(await users.FindAsync(id) ?? throw new PlatformException(T("The user no longer exists.")));
    }

    /// <summary>The user's row, if the acting user can change it: a technician cannot touch platform staff.</summary>
    private async Task<CenterUser> RequireManageableAsync(Guid id, CancellationToken cancellationToken)
    {
        here.Scope.RequireStaff();
        var current = await ReloadAsync(id, cancellationToken);
        if (here.Scope.Level != AdminCenterLevel.Super && PlatformUserSource.Split(current.PlatformRoles).Any(r => SecurityDefaults.StaffRoles.Contains(r)))
            throw new PermissionDeniedException(T("Only a super administrator manages super administrators and technicians. ({0})", AdminCenterErrors.StaffOnlyBySuper));
        return current;
    }

    private async Task<CenterUser> ReloadAsync(Guid id, CancellationToken cancellationToken)
        => (await ReadAsync(TableSourceQuery.All, cancellationToken)).FirstOrDefault(u => u.SystemId == id) ?? throw new PlatformException(T("The user no longer exists."));
}

/// <summary>
/// Each user's platform roles; only the super administrator grants and removes Administrator and Technician.
/// </summary>
public sealed class CenterUserRoleSource(UserService users, SecurityHere here) : TableSource<CenterUserRole>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Delete;

    public override bool CanAccess(ICurrentUser user) => here.Scope.IsStaff;

    public override async Task<IReadOnlyList<CenterUserRole>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var list = await users.ListAsync(cancellationToken);
        if (query.TryGet<Guid>(nameof(CenterUserRole.UserId), out var userId))
            list = [.. list.Where(u => u.Id == userId)];
        return [.. list.SelectMany(u => u.Roles.Select(role => new CenterUserRole { UserId = u.Id, RoleName = role }))];
    }

    public override async Task<CenterUserRole> InsertAsync(CenterUserRole row, CancellationToken cancellationToken)
    {
        var user = await FindAsync(row.UserId, cancellationToken);
        Require(user, row.RoleName);
        if (user.Roles.Contains(row.RoleName, StringComparer.Ordinal))
            throw new PlatformException(T("The user already has the role {0}.", row.RoleName));
        await users.UpdateAsync(user.Id, user.DisplayName, [.. user.Roles, row.RoleName], user.UserCode ?? string.Empty);
        return row;
    }

    public override async Task DeleteAsync(CenterUserRole row, CancellationToken cancellationToken)
    {
        var user = await FindAsync(row.UserId, cancellationToken);
        Require(user, row.RoleName);
        await users.UpdateAsync(user.Id, user.DisplayName, [.. user.Roles.Where(r => r != row.RoleName)], user.UserCode ?? string.Empty);
    }

    private void Require(UserSummary user, string role)
    {
        here.Scope.RequireStaff();
        if (here.Scope.Level != AdminCenterLevel.Super
            && (SecurityDefaults.StaffRoles.Contains(role) || user.Roles.Any(r => SecurityDefaults.StaffRoles.Contains(r))))
            throw new PermissionDeniedException(T("Only a super administrator manages super administrators and technicians. ({0})", AdminCenterErrors.StaffOnlyBySuper));
    }

    private async Task<UserSummary> FindAsync(Guid id, CancellationToken cancellationToken)
        => (await users.ListAsync(cancellationToken)).FirstOrDefault(u => u.Id == id) ?? throw new PlatformException(T("The user no longer exists."));
}

/// <summary>The UI languages: the ones the platform ships translated.</summary>
public sealed class PlatformLanguageSource : TableSource<PlatformLanguage>
{
    public override Task<IReadOnlyList<PlatformLanguage>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<PlatformLanguage>>([.. UserCultures.Languages.Select(l => new PlatformLanguage { Code = l, Name = UserCultures.LanguageName(l) })]);
}

/// <summary>The regions offered, each with its name in its own language.</summary>
public sealed class PlatformRegionSource : TableSource<PlatformRegion>
{
    public override Task<IReadOnlyList<PlatformRegion>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<PlatformRegion>>([.. UserCultures.Regions.Select(r => new PlatformRegion { Code = r, Name = UserCultures.RegionName(r) })]);
}

/// <summary>The settings of whoever opens it: a single row, their own. Anyone signed in.</summary>
public sealed class UserSettingsSource(UserService users, ICurrentUser me, DotFoundry.Runtime.UserTimeZone zone, AccountSecurity accounts,
    DotFoundry.Runtime.Branding.InstanceBrandingService branding, RoleCenterService roleCenters, EnvironmentAccessor session, AccountPasskeys passkeys) : TableSource<UserSettings>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Modify;

    public override async Task<IReadOnlyList<UserSettings>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var user = await users.FindAsync(me.UserId);
        // The key is only shown during setup: once enabled it is no longer needed and is not shown again.
        var pending = user is { TwoFactorEnabled: false } ? await accounts.AuthenticatorAsync(user, UserSettingsCard.Issuer(branding)) : null;
        var inEnvironment = !session.Current.IsControlPlane;
        var profile = inEnvironment ? (await roleCenters.ListUserProfilesAsync(cancellationToken)).GetValueOrDefault(me.UserId) : null;
        return [new UserSettings
        {
            UserName = user?.Email ?? me.DisplayName, ProfileCode = profile, HasProfiles = inEnvironment, Language = UserCultures.Language(user?.Language), Region = UserCultures.Region(user?.Region),
            TimeZone = user?.TimeZone, Example = Example(user?.Language, user?.Region),
            TwoStepVerification = user?.TwoFactorEnabled == true,
            Passkeys = user is null ? 0 : (await passkeys.ListAsync(user)).Count, PasskeysAvailable = await passkeys.IsAvailableAsync(cancellationToken),
            AuthenticatorKey = pending?.Key ?? string.Empty, AuthenticatorSetup = pending?.Uri ?? string.Empty,
        }];
    }

    public override async Task<UserSettings> ModifyAsync(UserSettings row, CancellationToken cancellationToken)
    {
        if (await users.FindAsync(me.UserId) is null)
            throw new PlatformException(T("Only a signed-in user has settings."));
        await users.SetCultureAsync(me.UserId, string.IsNullOrWhiteSpace(row.Language) ? null : row.Language, string.IsNullOrWhiteSpace(row.Region) ? null : row.Region);
        await users.SetTimeZoneAsync(me.UserId, row.TimeZone);
        if (!session.Current.IsControlPlane)
        {
            var profile = string.IsNullOrWhiteSpace(row.ProfileCode) ? null : row.ProfileCode.Trim();
            if (profile != (await roleCenters.ListUserProfilesAsync(cancellationToken)).GetValueOrDefault(me.UserId))
                await roleCenters.SetUserProfileAsync(me.UserId, profile, cancellationToken);
        }
        // The time zone applies to this session right away; language and region with "Apply" (reload with the culture
        // cookie).
        zone.Preferred = string.IsNullOrWhiteSpace(row.TimeZone) ? null : row.TimeZone.Trim();
        return (await ReadAsync(TableSourceQuery.All, cancellationToken))[0];
    }

    /// <summary>A date and an amount in the region (or the language's, or the current one).</summary>
    internal static string Example(string? language, string? region)
    {
        var culture = UserCultures.Region(region) is { } r ? CultureInfo.GetCultureInfo(r)
            : UserCultures.Language(language) is { } l ? CultureInfo.GetCultureInfo(UserCultures.RegionFor(l))
            : CultureInfo.CurrentCulture;
        var now = DateTime.Now;
        return string.Join(" · ", now.ToString("D", culture), now.ToString("t", culture), 1234567.89m.ToString("N2", culture));
    }
}

/// <summary>The passkeys of whoever opens "My passkeys": renamed and removed here, added on the account screen.</summary>
public sealed class MyPasskeySource(UserService users, ICurrentUser me, AccountPasskeys passkeys) : TableSource<MyPasskey>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Modify | TableOperations.Delete;

    public override async Task<IReadOnlyList<MyPasskey>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => await users.FindAsync(me.UserId) is { } user
            ? [.. (await passkeys.ListAsync(user)).Select(p => new MyPasskey { Id = p.Id, Name = p.Name, CreatedAt = p.CreatedAt, BackedUp = p.BackedUp })]
            : [];

    public override async Task<MyPasskey> ModifyAsync(MyPasskey row, CancellationToken cancellationToken)
    {
        await passkeys.RenameAsync(await MeAsync(), row.Id, row.Name);
        return row;
    }

    public override async Task DeleteAsync(MyPasskey row, CancellationToken cancellationToken)
        => await passkeys.RemoveAsync(await MeAsync(), row.Id);

    private async Task<Model.AppUser> MeAsync()
        => await users.FindAsync(me.UserId) ?? throw new PlatformException(T("Only a signed-in user has settings."));
}
