using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Security;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// Lleva a <c>dotfoundry_security.permission_set</c> los conjuntos de permisos declarados en código (<c>[PermissionSet]</c>):
/// se crean o actualizan por código, marcados como del
/// sistema (no se editan ni se borran en pantalla), con una línea por tabla (<c>esquema.tabla</c>) y por página (el
/// nombre del tipo). El administrador los asigna a roles. Un conjunto creado a mano con el mismo código no se toca: se
/// avisa en el registro y el de la extensión no se publica hasta que se renombre uno de los dos.
/// </summary>
public sealed class PermissionSetSync(IServiceScopeFactory scopes, PermissionCache cache, ILogger<PermissionSetSync> logger) : IPermissionSetSync
{
    public async Task SyncAsync(IReadOnlyList<PermissionSetMetadata> permissionSets, CancellationToken cancellationToken = default)
    {
        if (permissionSets.Count == 0) return;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SecurityDbContext>();
        var codes = permissionSets.Select(p => p.Code).ToList();
        var existing = await db.PermissionSets.Include(s => s.Entries).Where(s => codes.Contains(s.Code)).ToListAsync(cancellationToken);
        var changed = false;
        foreach (var declared in permissionSets)
        {
            var set = existing.FirstOrDefault(s => s.Code == declared.Code);
            if (set is { IsSystem: false })
            {
                logger.LogWarning("El conjunto de permisos {Code} ya existe creado a mano; el declarado por la extensión {Extension} no se publica.", declared.Code, declared.Extension.Id);
                continue;
            }
            var entries = Entries(declared).ToList();
            if (set is not null && set.Name == declared.Name && SameEntries(set.Entries, entries))
                continue;
            if (set is null)
            {
                set = new PermissionSet { Id = Guid.CreateVersion7(), Code = declared.Code, IsSystem = true };
                db.PermissionSets.Add(set);
            }
            else
            {
                db.PermissionSetEntries.RemoveRange(set.Entries);
                set.Entries = [];
            }
            set.Name = declared.Name;
            foreach (var entry in entries)
            {
                entry.Id = Guid.CreateVersion7();
                entry.PermissionSetId = set.Id;
                set.Entries.Add(entry);
                db.PermissionSetEntries.Add(entry);
            }
            changed = true;
        }
        if (!changed) return;
        await db.SaveChangesAsync(cancellationToken);
        cache.Invalidate();
        logger.LogInformation("Conjuntos de permisos sincronizados desde el código: {Codes}.", string.Join(", ", codes));
    }

    /// <summary>Las líneas de un conjunto declarado en código, como las guarda la base (también las usa el kit de pruebas).</summary>
    public static IEnumerable<PermissionSetEntry> Entries(PermissionSetMetadata declared)
    {
        var indirect = declared.Indirect.ToDictionary(t => t.Table, t => t.Permission);
        var direct = declared.Tables.ToDictionary(t => t.Table, t => t.Permission);
        foreach (var table in direct.Keys.Union(indirect.Keys).OrderBy(t => t.Schema).ThenBy(t => t.Name))
        {
            var permission = direct.GetValueOrDefault(table);
            yield return new PermissionSetEntry
            {
                ObjectType = PermissionObjectType.Table,
                ObjectName = $"{table.Schema}.{table.Name}",
                Read = permission.HasFlag(DotFoundry.Security.TablePermission.Read),
                Insert = permission.HasFlag(DotFoundry.Security.TablePermission.Insert),
                Modify = permission.HasFlag(DotFoundry.Security.TablePermission.Modify),
                Delete = permission.HasFlag(DotFoundry.Security.TablePermission.Delete),
                Indirect = indirect.GetValueOrDefault(table) & ~permission,
            };
        }
        foreach (var page in declared.Pages.OrderBy(p => p.ClrType.FullName, StringComparer.Ordinal))
            yield return new PermissionSetEntry { ObjectType = PermissionObjectType.Page, ObjectName = page.ClrType.FullName!, Execute = true };
        foreach (var report in declared.Reports.OrderBy(r => r.ClrType.FullName, StringComparer.Ordinal))
            yield return new PermissionSetEntry { ObjectType = PermissionObjectType.Report, ObjectName = report.ClrType.FullName!, Execute = true };
    }

    private static bool SameEntries(IReadOnlyCollection<PermissionSetEntry> current, IReadOnlyCollection<PermissionSetEntry> wanted)
    {
        static (PermissionObjectType, string, bool, bool, bool, bool, bool, DotFoundry.Security.TablePermission) Shape(PermissionSetEntry e) => (e.ObjectType, e.ObjectName, e.Read, e.Insert, e.Modify, e.Delete, e.Execute, e.Indirect);
        return current.Count == wanted.Count && current.Select(Shape).Order().SequenceEqual(wanted.Select(Shape).Order());
    }
}
