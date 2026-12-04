using Microsoft.EntityFrameworkCore;
using DotFoundry.Security.Model;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Services;

/// <summary>A permission set line as the screen edits it: object and permissions.</summary>
public sealed record PermissionEntryInput(PermissionObjectType ObjectType, string ObjectName, bool Read, bool Insert, bool Modify, bool Delete, bool Execute)
{
    /// <summary>Indirect permissions on the table.</summary>
    public TablePermission Indirect { get; init; }

    public bool IsEmpty => !(Read || Insert || Modify || Delete || Execute) && Indirect == TablePermission.None;
}

/// <summary>
/// Creates, edits and deletes permission sets ("Permission sets" page, <c>PlatformPermissionSetList</c>).
/// </summary>
public sealed class PermissionSetService(SecurityDbContext db, PermissionCache cache)
{
    public Task<List<PermissionSet>> ListAsync(CancellationToken cancellationToken = default)
        => db.PermissionSets.AsNoTracking().Include(s => s.Entries).OrderBy(s => s.Code).ToListAsync(cancellationToken);

    public Task<PermissionSet?> FindAsync(Guid id, CancellationToken cancellationToken = default)
        => db.PermissionSets.AsNoTracking().Include(s => s.Entries).FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

    /// <summary>
    /// Creates or updates a set with its lines; lines without any permission are discarded. A new set can belong to an
    /// organization (<paramref name="customerCode"/>); an existing set's organization does not change.
    /// </summary>
    public async Task<PermissionSet> SaveAsync(Guid? id, string code, string name, IReadOnlyList<PermissionEntryInput> entries, CancellationToken cancellationToken = default,
        string? customerCode = null)
    {
        code = code.Trim().ToUpperInvariant();
        name = name.Trim();
        if (code.Length == 0) throw new PlatformException(T("The permission set needs a code."));
        if (name.Length == 0) throw new PlatformException(T("The permission set needs a name."));
        if (await db.PermissionSets.AnyAsync(s => s.Code == code && s.Id != id, cancellationToken))
            throw new PlatformException(T("There is already a permission set with code '{0}'.", code));

        PermissionSet set;
        if (id is { } existing)
        {
            set = await db.PermissionSets.FirstOrDefaultAsync(s => s.Id == existing, cancellationToken)
                ?? throw new PlatformException(T("The permission set no longer exists."));
            if (set.IsSystem) throw new PlatformException(T("The system permission set '{0}' cannot be changed.", set.Code));
            // Lines are replaced entirely. The context lives as long as the circuit, so any tracked lines are detached.
            await db.PermissionSetEntries.Where(e => e.PermissionSetId == existing).ExecuteDeleteAsync(cancellationToken);
            foreach (var tracked in db.ChangeTracker.Entries<PermissionSetEntry>().Where(e => e.Entity.PermissionSetId == existing).ToList())
                tracked.State = EntityState.Detached;
            set.Entries = [];
        }
        else
        {
            set = new PermissionSet { Id = Guid.CreateVersion7(), CustomerCode = string.IsNullOrWhiteSpace(customerCode) ? null : customerCode.Trim() };
            db.PermissionSets.Add(set);
        }
        set.Code = code;
        set.Name = name;
        foreach (var entry in entries.Where(e => !e.IsEmpty).DistinctBy(e => (e.ObjectType, e.ObjectName)))
        {
            var line = new PermissionSetEntry
            {
                Id = Guid.CreateVersion7(),
                PermissionSetId = set.Id,
                ObjectType = entry.ObjectType,
                ObjectName = entry.ObjectName,
                Read = entry.ObjectType == PermissionObjectType.Table && entry.Read,
                Insert = entry.ObjectType == PermissionObjectType.Table && entry.Insert,
                Modify = entry.ObjectType == PermissionObjectType.Table && entry.Modify,
                Delete = entry.ObjectType == PermissionObjectType.Table && entry.Delete,
                Execute = entry.ObjectType is PermissionObjectType.Page or PermissionObjectType.Report && entry.Execute,
                Indirect = entry.ObjectType == PermissionObjectType.Table ? entry.Indirect & TablePermission.All : TablePermission.None,
            };
            set.Entries.Add(line);
            db.PermissionSetEntries.Add(line);
        }
        await db.SaveChangesAsync(cancellationToken);
        cache.Invalidate();
        return set;
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var set = await db.PermissionSets.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (set is null) return;
        if (set.IsSystem) throw new PlatformException(T("The system permission set '{0}' cannot be deleted.", set.Code));
        db.PermissionSets.Remove(set);
        await db.SaveChangesAsync(cancellationToken);
        cache.Invalidate();
    }
}
