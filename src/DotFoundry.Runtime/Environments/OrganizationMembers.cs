using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.ControlPlane;
using DotFoundry.Data;

namespace DotFoundry.Runtime.Environments;

/// <summary>A member of an organization, as the platform stores it.</summary>
public sealed record OrganizationMembership(string CustomerCode, Guid UserId, OrganizationRole Role, MemberSource Source);

/// <summary>
/// Organization members (<see cref="CustomerMember"/>), read from the control plane and cached in memory: membership and
/// the admin center query them on every operation. Every change goes through here and clears the cache. Singleton.
/// </summary>
public sealed class OrganizationMembers(EnvironmentRegistry registry, IServiceScopeFactory scopes)
{
    private volatile IReadOnlyList<OrganizationMembership>? _all;

    /// <summary>All members of all organizations.</summary>
    public IReadOnlyList<OrganizationMembership> All => _all ??= Load();

    /// <summary>The members of an organization.</summary>
    public IReadOnlyList<OrganizationMembership> Of(string customerCode)
        => [.. All.Where(m => string.Equals(m.CustomerCode, customerCode, StringComparison.OrdinalIgnoreCase))];

    /// <summary>The organizations of a user.</summary>
    public IReadOnlyList<OrganizationMembership> OrganizationsOf(Guid userId) => [.. All.Where(m => m.UserId == userId)];

    /// <summary>Whether the user is a member (or owner) of the organization.</summary>
    public bool IsMember(Guid userId, string customerCode)
        => All.Any(m => m.UserId == userId && string.Equals(m.CustomerCode, customerCode, StringComparison.OrdinalIgnoreCase));

    /// <summary>The organizations the user owns.</summary>
    public IReadOnlyList<string> OwnedBy(Guid userId) => [.. All.Where(m => m.UserId == userId && m.Role == OrganizationRole.Owner).Select(m => m.CustomerCode)];

    /// <summary>Adds the member or changes their role (and source).</summary>
    public async Task SaveAsync(string customerCode, Guid userId, OrganizationRole role, MemberSource source, CancellationToken cancellationToken = default)
    {
        await WriteAsync(async db =>
        {
            var row = await db.Set<CustomerMember>().FirstOrDefaultAsync(m => m.CustomerCode == customerCode && m.UserId == userId, cancellationToken);
            if (row is null)
                db.Add(new CustomerMember { CustomerCode = customerCode, UserId = userId, Role = role, Source = source });
            else
            {
                row.Role = role;
                row.Source = source;
            }
        }, cancellationToken);
    }

    /// <summary>Removes the user from the organization.</summary>
    public Task RemoveAsync(string customerCode, Guid userId, CancellationToken cancellationToken = default)
        => WriteAsync(async db => db.RemoveRange(await db.Set<CustomerMember>().Where(m => m.CustomerCode == customerCode && m.UserId == userId).ToListAsync(cancellationToken)), cancellationToken);

    /// <summary>Removes the user from all their organizations (when the user is deleted from the platform).</summary>
    public Task ForgetUserAsync(Guid userId, CancellationToken cancellationToken = default)
        => WriteAsync(async db => db.RemoveRange(await db.Set<CustomerMember>().Where(m => m.UserId == userId).ToListAsync(cancellationToken)), cancellationToken);

    /// <summary>Removes all members of an organization (when it is deleted).</summary>
    public Task ForgetOrganizationAsync(string customerCode, CancellationToken cancellationToken = default)
        => WriteAsync(async db => db.RemoveRange(await db.Set<CustomerMember>().Where(m => m.CustomerCode == customerCode).ToListAsync(cancellationToken)), cancellationToken);

    /// <summary>
    /// Makes the memberships from one source (the identity provider) match the given list: adds, changes roles and removes those no longer
    /// present. Memberships from other sources are left untouched. Returns the organizations the user became owner of.
    /// </summary>
    public async Task<IReadOnlyList<string>> SyncAsync(Guid userId, MemberSource source, IReadOnlyCollection<(string CustomerCode, OrganizationRole Role)> memberships,
        CancellationToken cancellationToken = default)
    {
        var promoted = new List<string>();
        await WriteAsync(async db =>
        {
            var current = await db.Set<CustomerMember>().Where(m => m.UserId == userId).ToListAsync(cancellationToken);
            foreach (var row in current.Where(r => r.Source == source && !memberships.Any(m => string.Equals(m.CustomerCode, r.CustomerCode, StringComparison.OrdinalIgnoreCase))))
                db.Remove(row);
            foreach (var (customer, role) in memberships)
            {
                var row = current.FirstOrDefault(r => string.Equals(r.CustomerCode, customer, StringComparison.OrdinalIgnoreCase));
                if (row is null)
                {
                    db.Add(new CustomerMember { CustomerCode = customer, UserId = userId, Role = role, Source = source });
                    if (role == OrganizationRole.Owner) promoted.Add(customer);
                }
                else if (row.Source == source && row.Role != role)
                {
                    if (role == OrganizationRole.Owner) promoted.Add(customer);
                    row.Role = role;
                }
            }
        }, cancellationToken);
        return promoted;
    }

    /// <summary>Drops the cache; the next query reads the database again.</summary>
    public void Invalidate() => _all = null;

    private IReadOnlyList<OrganizationMembership> Load()
    {
        using var scope = registry.ControlPlane.CreateScope(scopes);
        using var context = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContext();
        return [.. context.Set<CustomerMember>().AsNoTracking().OrderBy(m => m.CustomerCode)
            .Select(m => new OrganizationMembership(m.CustomerCode, m.UserId, m.Role, m.Source))];
    }

    private async Task WriteAsync(Func<PlatformDbContext, Task> change, CancellationToken cancellationToken)
    {
        await using (var scope = registry.ControlPlane.CreateScope(scopes))
        await using (var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken))
        {
            await change(context);
            await context.SaveChangesAsync(cancellationToken);
        }
        Invalidate();
    }
}

/// <summary>
/// What security does when an environment changes: when a new one is registered, the owners of its organization get SUPER
/// in it (an assignment that can be removed); when it is deleted, its assignments go away. Without security, nothing.
/// </summary>
public interface IEnvironmentLifecycleEvents
{
    Task EnvironmentRegisteredAsync(string customerCode, string environmentName, CancellationToken cancellationToken = default);

    Task EnvironmentDeletedAsync(string environmentName, CancellationToken cancellationToken = default);

    Task OrganizationDeletedAsync(string customerCode, CancellationToken cancellationToken = default);
}
