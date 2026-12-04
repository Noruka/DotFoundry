using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Security.Model;
using DotFoundry.Tables;
using DotFoundry.Runtime.Environments;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Services;

/// <summary>A role assigned in an organization or an environment, with the role name.</summary>
public sealed record ScopedRole(Guid Id, Guid UserId, string RoleName, string CustomerCode, string? EnvironmentName)
{
    /// <summary>Whether it applies in the environment (assigned there or in its whole organization).</summary>
    public bool AppliesTo(string customerCode, string environmentName)
        => string.Equals(CustomerCode, customerCode, StringComparison.OrdinalIgnoreCase)
            && (EnvironmentName is null || string.Equals(EnvironmentName, environmentName, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Roles by scope (<see cref="RoleAssignment"/>): read once and kept in memory, because permissions query them on every
/// operation; every change goes through here and clears the cache (and the permission cache). Also grants the owners'
/// default SUPER (<see cref="GrantOwnerDefaultsAsync"/>). Singleton.
/// </summary>
public sealed class RoleAssignments(IServiceScopeFactory scopes, PermissionCache permissions)
{
    private volatile IReadOnlyList<ScopedRole>? _all;

    public IReadOnlyList<ScopedRole> All => _all ??= Load();

    /// <summary>A user's roles that apply in the environment.</summary>
    public IReadOnlyList<string> RolesIn(Guid userId, string customerCode, string environmentName)
        => [.. All.Where(a => a.UserId == userId && a.AppliesTo(customerCode, environmentName)).Select(a => a.RoleName).Distinct(StringComparer.Ordinal)];

    /// <summary>A user's assignments in an organization (organization-wide and in its environments).</summary>
    public IReadOnlyList<ScopedRole> Of(Guid userId, string customerCode)
        => [.. All.Where(a => a.UserId == userId && string.Equals(a.CustomerCode, customerCode, StringComparison.OrdinalIgnoreCase))];

    /// <summary>
    /// Assigns the role in the organization (no environment) or in one of its environments. Platform roles are not
    /// assigned here (DF0356).
    /// </summary>
    public async Task AddAsync(Guid userId, string roleName, string customerCode, string? environmentName, CancellationToken cancellationToken = default)
    {
        if (SecurityDefaults.PlatformRoles.Contains(roleName, StringComparer.OrdinalIgnoreCase))
            throw new PlatformException(T("The role {0} belongs to the platform: it cannot be assigned in an organization or an environment. ({1})", roleName, AdminCenterErrors.PlatformRole));
        await WriteAsync(async db =>
        {
            var role = await db.Roles.FirstOrDefaultAsync(r => r.Name == roleName, cancellationToken)
                ?? throw new PlatformException(T("The role no longer exists."));
            if (role.CustomerCode is { } owner && !string.Equals(owner, customerCode, StringComparison.OrdinalIgnoreCase))
                throw new PlatformException(T("The role {0} belongs to another organization. ({1})", roleName, AdminCenterErrors.NotYourOrganization));
            if (await db.RoleAssignments.AnyAsync(a => a.UserId == userId && a.RoleId == role.Id && a.CustomerCode == customerCode && a.EnvironmentName == environmentName, cancellationToken))
                throw new PlatformException(T("The user already has the role {0}.", roleName));
            db.RoleAssignments.Add(new RoleAssignment { Id = Guid.CreateVersion7(), UserId = userId, RoleId = role.Id, CustomerCode = customerCode, EnvironmentName = environmentName });
        }, cancellationToken);
    }

    /// <summary>Removes the assignment (the role in that exact scope).</summary>
    public Task RemoveAsync(Guid userId, string roleName, string customerCode, string? environmentName, CancellationToken cancellationToken = default)
        => WriteAsync(async db => db.RoleAssignments.RemoveRange(await db.RoleAssignments
            .Where(a => a.UserId == userId && a.Role.Name == roleName && a.CustomerCode == customerCode && a.EnvironmentName == environmentName).ToListAsync(cancellationToken)), cancellationToken);

    /// <summary>Removes all of the user's assignments in the organization (when they stop being a member).</summary>
    public Task ForgetMemberAsync(Guid userId, string customerCode, CancellationToken cancellationToken = default)
        => WriteAsync(async db => db.RoleAssignments.RemoveRange(await db.RoleAssignments.Where(a => a.UserId == userId && a.CustomerCode == customerCode).ToListAsync(cancellationToken)), cancellationToken);

    /// <summary>When an environment is deleted: its assignments and default SUPER records.</summary>
    public Task ForgetEnvironmentAsync(string environmentName, CancellationToken cancellationToken = default)
        => WriteAsync(async db =>
        {
            db.RoleAssignments.RemoveRange(await db.RoleAssignments.Where(a => a.EnvironmentName == environmentName).ToListAsync(cancellationToken));
            db.OwnerDefaultGrants.RemoveRange(await db.OwnerDefaultGrants.Where(g => g.EnvironmentName == environmentName).ToListAsync(cancellationToken));
        }, cancellationToken);

    /// <summary>When an organization is deleted: its assignments, and its own roles and sets.</summary>
    public Task ForgetOrganizationAsync(string customerCode, CancellationToken cancellationToken = default)
        => WriteAsync(async db =>
        {
            db.RoleAssignments.RemoveRange(await db.RoleAssignments.Where(a => a.CustomerCode == customerCode).ToListAsync(cancellationToken));
            db.Roles.RemoveRange(await db.Roles.Where(r => r.CustomerCode == customerCode).ToListAsync(cancellationToken));
            db.PermissionSets.RemoveRange(await db.PermissionSets.Where(s => s.CustomerCode == customerCode).ToListAsync(cancellationToken));
        }, cancellationToken);

    /// <summary>
    /// An owner's default SUPER: the <see cref="SecurityDefaults.SuperuserRole"/> role in each environment of their
    /// organization where they have not received it yet. It is recorded as granted, so if someone removes it inside the
    /// environment it does not come back on its own.
    /// </summary>
    public Task GrantOwnerDefaultsAsync(Guid userId, string customerCode, IEnumerable<string> environmentNames, CancellationToken cancellationToken = default)
        => WriteAsync(async db =>
        {
            var role = await db.Roles.FirstOrDefaultAsync(r => r.Name == SecurityDefaults.SuperuserRole, cancellationToken);
            if (role is null || !await db.Users.AnyAsync(u => u.Id == userId, cancellationToken)) return;
            foreach (var environment in environmentNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (await db.OwnerDefaultGrants.AnyAsync(g => g.UserId == userId && g.EnvironmentName == environment, cancellationToken))
                    continue;
                db.OwnerDefaultGrants.Add(new OwnerDefaultGrant { UserId = userId, EnvironmentName = environment });
                if (!await db.RoleAssignments.AnyAsync(a => a.UserId == userId && a.RoleId == role.Id && a.CustomerCode == customerCode && a.EnvironmentName == environment, cancellationToken))
                    db.RoleAssignments.Add(new RoleAssignment { Id = Guid.CreateVersion7(), UserId = userId, RoleId = role.Id, CustomerCode = customerCode, EnvironmentName = environment });
            }
        }, cancellationToken);

    /// <summary>Clears the cached roles (and the permission cache, which depends on roles).</summary>
    public void Invalidate()
    {
        _all = null;
        permissions.Invalidate();
    }

    private IReadOnlyList<ScopedRole> Load()
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SecurityDbContext>();
        return [.. db.RoleAssignments.AsNoTracking().Select(a => new ScopedRole(a.Id, a.UserId, a.Role.Name!, a.CustomerCode, a.EnvironmentName))];
    }

    private async Task WriteAsync(Func<SecurityDbContext, Task> change, CancellationToken cancellationToken)
    {
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SecurityDbContext>();
            await change(db);
            await db.SaveChangesAsync(cancellationToken);
        }
        Invalidate();
    }
}

/// <summary>
/// What security does when environments and organizations change: a new environment gives SUPER to its organization's
/// owners; a deleted environment or organization takes its assignments with it.
/// </summary>
public sealed class SecurityLifecycleEvents(RoleAssignments assignments, OrganizationMembers members) : IEnvironmentLifecycleEvents
{
    public async Task EnvironmentRegisteredAsync(string customerCode, string environmentName, CancellationToken cancellationToken = default)
    {
        foreach (var owner in members.Of(customerCode).Where(m => m.Role == DotFoundry.ControlPlane.OrganizationRole.Owner))
            await assignments.GrantOwnerDefaultsAsync(owner.UserId, customerCode, [environmentName], cancellationToken);
    }

    public Task EnvironmentDeletedAsync(string environmentName, CancellationToken cancellationToken = default)
        => assignments.ForgetEnvironmentAsync(environmentName, cancellationToken);

    public Task OrganizationDeletedAsync(string customerCode, CancellationToken cancellationToken = default)
        => assignments.ForgetOrganizationAsync(customerCode, cancellationToken);
}
