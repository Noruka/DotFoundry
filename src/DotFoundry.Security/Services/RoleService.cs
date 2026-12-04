using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Security.Model;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Services;

/// <summary>Un rol con los códigos de sus conjuntos de permisos, para la pantalla de roles.</summary>
public sealed record RoleSummary(Guid Id, string Name, string? Description, bool IsSystem, IReadOnlyList<string> PermissionSets, int Users, int Clients, string? CustomerCode = null);

/// <summary>Alta, edición y borrado de roles y de sus conjuntos de permisos (página «Roles», <c>PlatformRoleList</c>).</summary>
public sealed class RoleService(SecurityDbContext db, RoleManager<AppRole> roles, UserManager<AppUser> users, PermissionCache cache)
{
    public async Task<List<RoleSummary>> ListAsync(CancellationToken cancellationToken = default)
    {
        var list = await db.Roles.AsNoTracking()
            .OrderBy(r => r.Name)
            .Select(r => new
            {
                r.Id, r.Name, r.Description, r.IsSystem, r.CustomerCode,
                Sets = r.PermissionSets.Select(l => l.PermissionSet.Code).OrderBy(c => c).ToList(),
                Users = db.UserRoles.Count(ur => ur.RoleId == r.Id) + db.RoleAssignments.Where(a => a.RoleId == r.Id).Select(a => a.UserId).Distinct().Count(),
                Clients = db.ClientRoles.Count(cr => cr.RoleId == r.Id),
            })
            .ToListAsync(cancellationToken);
        return list.Select(r => new RoleSummary(r.Id, r.Name!, r.Description, r.IsSystem, r.Sets, r.Users, r.Clients, r.CustomerCode)).ToList();
    }

    public Task<List<AppRole>> AllAsync(CancellationToken cancellationToken = default)
        => db.Roles.AsNoTracking().OrderBy(r => r.Name).ToListAsync(cancellationToken);

    /// <summary>Crea o cambia un rol; uno nuevo puede ser de una organización (<paramref name="customerCode"/>, 26/11/2026).</summary>
    public async Task<AppRole> SaveAsync(Guid? id, string name, string? description, IReadOnlyCollection<Guid> permissionSetIds, CancellationToken cancellationToken = default,
        string? customerCode = null)
    {
        name = name.Trim();
        if (name.Length == 0) throw new PlatformException(T("The role needs a name."));
        AppRole role;
        if (id is { } existing)
        {
            role = await db.Roles.Include(r => r.PermissionSets).FirstOrDefaultAsync(r => r.Id == existing, cancellationToken)
                ?? throw new PlatformException(T("The role no longer exists."));
            if (role.IsSystem && !string.Equals(role.Name, name, StringComparison.Ordinal))
                throw new PlatformException(T("The system role '{0}' cannot be renamed.", role.Name));
            role.Name = name;
            role.Description = description?.Trim();
            Check(await roles.UpdateAsync(role));
            db.RolePermissionSets.RemoveRange(role.PermissionSets.Where(l => !permissionSetIds.Contains(l.PermissionSetId)));
            foreach (var setId in permissionSetIds.Where(s => role.PermissionSets.All(l => l.PermissionSetId != s)))
                db.RolePermissionSets.Add(new RolePermissionSet { RoleId = role.Id, PermissionSetId = setId });
        }
        else
        {
            role = new AppRole { Id = Guid.CreateVersion7(), Name = name, Description = description?.Trim(), CustomerCode = string.IsNullOrWhiteSpace(customerCode) ? null : customerCode.Trim() };
            Check(await roles.CreateAsync(role));
            foreach (var setId in permissionSetIds.Distinct())
                db.RolePermissionSets.Add(new RolePermissionSet { RoleId = role.Id, PermissionSetId = setId });
        }
        await db.SaveChangesAsync(cancellationToken);
        cache.Invalidate();
        return role;
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var role = await db.Roles.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (role is null) return;
        if (role.IsSystem) throw new PlatformException(T("The system role '{0}' cannot be deleted.", role.Name));
        // Quien lo tenía pierde sus permisos pero conserva la sesión: se renueva su sello para que la cookie se reevalúe.
        foreach (var user in await users.GetUsersInRoleAsync(role.Name!))
            await users.UpdateSecurityStampAsync(user);
        Check(await roles.DeleteAsync(role));
        cache.Invalidate();
    }

    internal static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new PlatformException(string.Join(" ", result.Errors.Select(e => e.Description)));
    }
}
