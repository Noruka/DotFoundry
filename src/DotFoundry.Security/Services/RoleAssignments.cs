using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Security.Model;
using DotFoundry.Tables;
using DotFoundry.Runtime.Environments;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Services;

/// <summary>Un rol asignado en una organización o en un entorno, con el nombre del rol.</summary>
public sealed record ScopedRole(Guid Id, Guid UserId, string RoleName, string CustomerCode, string? EnvironmentName)
{
    /// <summary>Si vale en el entorno (asignado en él o en toda su organización).</summary>
    public bool AppliesTo(string customerCode, string environmentName)
        => string.Equals(CustomerCode, customerCode, StringComparison.OrdinalIgnoreCase)
            && (EnvironmentName is null || string.Equals(EnvironmentName, environmentName, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Los roles por ámbito (26/11/2026, <see cref="RoleAssignment"/>): leídos una vez y guardados en memoria, porque los
/// permisos los consultan en cada operación; cualquier cambio pasa por aquí y vacía lo guardado (y la caché de permisos).
/// También da el SUPER por defecto de los propietarios (<see cref="GrantOwnerDefaultsAsync"/>). Singleton.
/// </summary>
public sealed class RoleAssignments(IServiceScopeFactory scopes, PermissionCache permissions)
{
    private volatile IReadOnlyList<ScopedRole>? _all;

    public IReadOnlyList<ScopedRole> All => _all ??= Load();

    /// <summary>Los roles de un usuario que valen en el entorno.</summary>
    public IReadOnlyList<string> RolesIn(Guid userId, string customerCode, string environmentName)
        => [.. All.Where(a => a.UserId == userId && a.AppliesTo(customerCode, environmentName)).Select(a => a.RoleName).Distinct(StringComparer.Ordinal)];

    /// <summary>Las asignaciones de un usuario en una organización (las de toda ella y las de sus entornos).</summary>
    public IReadOnlyList<ScopedRole> Of(Guid userId, string customerCode)
        => [.. All.Where(a => a.UserId == userId && string.Equals(a.CustomerCode, customerCode, StringComparison.OrdinalIgnoreCase))];

    /// <summary>Asigna el rol en la organización (sin entorno) o en uno de sus entornos. Los roles de la plataforma no se asignan aquí (DF0356).</summary>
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

    /// <summary>Quita la asignación (el rol en ese ámbito exacto).</summary>
    public Task RemoveAsync(Guid userId, string roleName, string customerCode, string? environmentName, CancellationToken cancellationToken = default)
        => WriteAsync(async db => db.RoleAssignments.RemoveRange(await db.RoleAssignments
            .Where(a => a.UserId == userId && a.Role.Name == roleName && a.CustomerCode == customerCode && a.EnvironmentName == environmentName).ToListAsync(cancellationToken)), cancellationToken);

    /// <summary>Quita todas las asignaciones del usuario en la organización (al dejar de ser miembro).</summary>
    public Task ForgetMemberAsync(Guid userId, string customerCode, CancellationToken cancellationToken = default)
        => WriteAsync(async db => db.RoleAssignments.RemoveRange(await db.RoleAssignments.Where(a => a.UserId == userId && a.CustomerCode == customerCode).ToListAsync(cancellationToken)), cancellationToken);

    /// <summary>Al borrar un entorno: sus asignaciones y las marcas de SUPER por defecto.</summary>
    public Task ForgetEnvironmentAsync(string environmentName, CancellationToken cancellationToken = default)
        => WriteAsync(async db =>
        {
            db.RoleAssignments.RemoveRange(await db.RoleAssignments.Where(a => a.EnvironmentName == environmentName).ToListAsync(cancellationToken));
            db.OwnerDefaultGrants.RemoveRange(await db.OwnerDefaultGrants.Where(g => g.EnvironmentName == environmentName).ToListAsync(cancellationToken));
        }, cancellationToken);

    /// <summary>Al borrar una organización: sus asignaciones, y sus roles y conjuntos propios.</summary>
    public Task ForgetOrganizationAsync(string customerCode, CancellationToken cancellationToken = default)
        => WriteAsync(async db =>
        {
            db.RoleAssignments.RemoveRange(await db.RoleAssignments.Where(a => a.CustomerCode == customerCode).ToListAsync(cancellationToken));
            db.Roles.RemoveRange(await db.Roles.Where(r => r.CustomerCode == customerCode).ToListAsync(cancellationToken));
            db.PermissionSets.RemoveRange(await db.PermissionSets.Where(s => s.CustomerCode == customerCode).ToListAsync(cancellationToken));
        }, cancellationToken);

    /// <summary>
    /// El SUPER por defecto de un propietario (Shiruka, 26/11/2026): el rol <see cref="SecurityDefaults.SuperuserRole"/> en cada
    /// entorno de su organización en el que todavía no lo recibió. Se apunta como dado, así que si alguien se lo quita dentro
    /// del entorno no vuelve solo.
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

    /// <summary>Olvida lo leído (también la caché de permisos, que depende de los roles).</summary>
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
/// Lo que la seguridad hace al cambiar los entornos y las organizaciones (26/11/2026): un entorno nuevo da SUPER a los
/// propietarios de su organización; un entorno o una organización borrados se llevan sus asignaciones.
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
