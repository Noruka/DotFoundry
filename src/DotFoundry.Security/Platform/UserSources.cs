using Microsoft.EntityFrameworkCore;
using DotFoundry.ControlPlane;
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
