using Microsoft.EntityFrameworkCore;
using DotFoundry.ControlPlane;
using DotFoundry.Extensions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Security.Services;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Platform;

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
