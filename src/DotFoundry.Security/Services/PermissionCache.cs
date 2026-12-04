using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// Effective permissions per role combination, computed once from the permission sets and kept until an administrator
/// changes something (<see cref="Invalidate"/>), so a list does not query the security database on every request.
/// Singleton.
/// </summary>
public sealed class PermissionCache(IServiceScopeFactory scopes)
{
    private readonly ConcurrentDictionary<string, EffectivePermissions> _byRoles = new(StringComparer.Ordinal);

    /// <summary>The permissions of whoever has these roles (union of their sets).</summary>
    public EffectivePermissions For(IReadOnlyCollection<string> roles)
    {
        if (roles.Count == 0)
            return EffectivePermissions.None;
        var key = string.Join("\n", roles.Order(StringComparer.Ordinal));
        return _byRoles.GetOrAdd(key, _ => Load(roles, login: false));
    }

    /// <summary>
    /// The permissions of a signed-in person: those of their roles plus the LOGIN set, which every user has without
    /// assignment (<see cref="SecurityDefaults.LoginPermissionSet"/>).
    /// </summary>
    public EffectivePermissions ForSignedIn(IReadOnlyCollection<string> roles)
    {
        var key = "\u0001" + string.Join("\n", roles.Order(StringComparer.Ordinal));
        return _byRoles.GetOrAdd(key, _ => Load(roles, login: true));
    }

    private int _version;

    /// <summary>
    /// Changes on every <see cref="Invalidate"/>: whoever cached effective permissions (a circuit) requests them again.
    /// </summary>
    public int Version => Volatile.Read(ref _version);

    /// <summary>Clears the computed permissions; called when a permission set or a role's assignment changes.</summary>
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
