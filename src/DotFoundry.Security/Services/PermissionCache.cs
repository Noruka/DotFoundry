using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// Permisos efectivos por combinación de roles, calculados una vez a partir de los conjuntos de permisos y guardados
/// hasta que un administrador cambie algo (<see cref="Invalidate"/>): así una lista no consulta la base de datos de
/// seguridad en cada petición. Singleton.
/// </summary>
public sealed class PermissionCache(IServiceScopeFactory scopes)
{
    private readonly ConcurrentDictionary<string, EffectivePermissions> _byRoles = new(StringComparer.Ordinal);

    /// <summary>Los permisos de quien tiene estos roles (unión de sus conjuntos).</summary>
    public EffectivePermissions For(IReadOnlyCollection<string> roles)
    {
        if (roles.Count == 0)
            return EffectivePermissions.None;
        var key = string.Join("\n", roles.Order(StringComparer.Ordinal));
        return _byRoles.GetOrAdd(key, _ => Load(roles, login: false));
    }

    /// <summary>
    /// Los permisos de una persona con sesión: los de sus roles más el conjunto LOGIN, que todo usuario tiene sin
    /// asignarlo (<see cref="SecurityDefaults.LoginPermissionSet"/>).
    /// </summary>
    public EffectivePermissions ForSignedIn(IReadOnlyCollection<string> roles)
    {
        var key = "\u0001" + string.Join("\n", roles.Order(StringComparer.Ordinal));
        return _byRoles.GetOrAdd(key, _ => Load(roles, login: true));
    }

    private int _version;

    /// <summary>Cambia con cada <see cref="Invalidate"/>: quien guardó unos permisos efectivos (un circuito) los vuelve a pedir.</summary>
    public int Version => Volatile.Read(ref _version);

    /// <summary>Olvida lo calculado; se llama al cambiar un conjunto de permisos o la asignación a un rol.</summary>
    public void Invalidate()
    {
        _byRoles.Clear();
        Interlocked.Increment(ref _version);
    }

    private EffectivePermissions Load(IReadOnlyCollection<string> roles, bool login)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SecurityDbContext>();
        var names = roles.ToList();
        var entries = db.RolePermissionSets.AsNoTracking()
            .Where(link => names.Contains(link.Role.Name!))
            .SelectMany(link => link.PermissionSet.Entries)
            .ToList();
        if (login)
            entries.AddRange(db.PermissionSetEntries.AsNoTracking().Where(e => e.PermissionSet.Code == SecurityDefaults.LoginPermissionSet));
        return EffectivePermissions.From(entries);
    }
}
