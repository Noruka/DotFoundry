using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Metadata;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Data;

/// <summary>
/// The permissions extension code runs with: the acting user's (<see cref="IPermissions"/>) plus the indirect
/// permissions the entry point declares with <see cref="IndirectPermissionAttribute"/>. The platform opens a frame when it
/// calls an action, a subscriber, a job, an install step or a table hook, and closes it on return. A nested frame
/// replaces the outer one instead of adding to it: the code performing the operation is what counts.
/// <list type="bullet">
/// <item><b>Reads</b>: <see cref="DataContext.Query{TEntity}()"/> (and what builds on it: <c>FindAsync</c>, <c>GetAsync</c>,
/// <c>SetupAsync</c>) requires read permission on the table immediately.</item>
/// <item><b>Writes</b>: pending <c>ChangeTracker</c> entries (added → insert, modified → modify, deleted → delete) are
/// checked when the frame closes, when a nested frame opens (against the outer one) and in
/// <see cref="DataContext.SaveChangesAsync"/>. An approved change is not checked again in the same unit of work; changes
/// pending when the first frame opens belong to the platform (<c>TableService</c> already checked them) and are accepted.</item>
/// </list>
/// Platform tables (<c>dotfoundry.*</c> extensions: number series, files, change log…) do not go through here: the
/// service that uses them protects them. A companion table (<see cref="TableExtension"/>) uses its base table's permissions.
/// </summary>
public sealed class CodeFrame : IDisposable
{
    private static readonly AsyncLocal<CodeFrame?> Ambient = new();
    private static readonly ConcurrentDictionary<MemberInfo, IReadOnlyDictionary<Type, TablePermission>> Declarations = new();
    private static readonly IReadOnlyDictionary<Type, TablePermission> Nothing = new Dictionary<Type, TablePermission>();

    private readonly CodeFrame? _previous;
    private readonly IReadOnlyDictionary<Type, TablePermission>? _previousDeclared;
    private bool _disposed;

    private CodeFrame(PlatformDbContext db, IPermissions permissions, IReadOnlyDictionary<Type, TablePermission> declared)
    {
        Db = db;
        Permissions = permissions;
        Declared = declared;
        _previous = Ambient.Value;
        _previousDeclared = CodeContext.Swap(declared);
        Ambient.Value = this;
    }

    /// <summary>The current frame, or null outside extension code.</summary>
    public static CodeFrame? Current => Ambient.Value;

    public PlatformDbContext Db { get; }
    public IPermissions Permissions { get; }

    /// <summary>The indirect permissions the entry point declares, by table class.</summary>
    public IReadOnlyDictionary<Type, TablePermission> Declared { get; }

    /// <summary>
    /// Opens a frame for the code of <paramref name="entry"/> (a method or a class; class and method declarations add up).
    /// Without <paramref name="permissions"/> (tests without security) nothing is checked. Changes pending so far are checked
    /// against the outer frame or, if there is none, accepted. Not <c>async</c>: the frame must be current in the caller.
    /// </summary>
    public static CodeFrame? Enter(PlatformDbContext db, IPermissions? permissions, params MemberInfo?[] entry)
    {
        if (permissions is null) return null;
        var outer = Ambient.Value;
        if (outer is not null && outer.Db == db) outer.Check();
        else Approve(db);
        return new CodeFrame(db, permissions, DeclaredBy(entry));
    }

    /// <summary>A frame for a table's hooks, with the permissions of the actor in the current frame (if there is one on that context).</summary>
    public static CodeFrame? EnterTable(PlatformDbContext db, Type tableType)
        => Ambient.Value is { } outer && outer.Db == db ? Enter(db, outer.Permissions, tableType) : null;

    /// <summary>What those members (the method and its class) declare with <see cref="IndirectPermissionAttribute"/>, summed per table.</summary>
    public static IReadOnlyDictionary<Type, TablePermission> DeclaredBy(params MemberInfo?[] members)
    {
        Dictionary<Type, TablePermission>? result = null;
        foreach (var member in members)
        {
            if (member is null) continue;
            foreach (var (table, permission) in Declarations.GetOrAdd(member, Read))
            {
                result ??= [];
                result[table] = result.GetValueOrDefault(table) | permission;
            }
        }
        return result ?? Nothing;

        static IReadOnlyDictionary<Type, TablePermission> Read(MemberInfo member)
        {
            var declared = new Dictionary<Type, TablePermission>();
            foreach (var attribute in member.GetCustomAttributes<IndirectPermissionAttribute>(inherit: false))
                declared[attribute.Table] = declared.GetValueOrDefault(attribute.Table) | attribute.Permission;
            return declared;
        }
    }

    /// <summary>What the frame allows on the table: direct permissions plus the indirect ones the code declares.</summary>
    public TablePermission Granted(Type tableType)
    {
        var granted = TablePermission.None;
        foreach (var permission in Single)
            if (Permissions.Can(tableType, permission)) granted |= permission;
        return granted | (Permissions.Indirect(tableType) & Declared.GetValueOrDefault(tableType));
    }

    private static readonly TablePermission[] Single = [TablePermission.Read, TablePermission.Insert, TablePermission.Modify, TablePermission.Delete];

    /// <summary>Demands a permission on a table now, with this frame (a read).</summary>
    public void Require(Type entityType, TablePermission permission)
    {
        if (Permissions.IsSuper) return;
        var table = TableOf(entityType);
        if (table is null || IsPlatform(table)) return;
        // Reading a query reads its tables: the permission, direct or indirect, is that of each one.
        if (table.Query is { } query)
        {
            foreach (var source in query.Sources) Require(source.ClrType, TablePermission.Read);
            return;
        }
        if ((Granted(table.ClrType) & permission) != permission)
            Deny(table, permission);
    }

    /// <summary>Checks the context's pending changes against this frame and accepts them.</summary>
    public void Check()
    {
        if (Permissions.IsSuper)
        {
            Approve(Db);
            return;
        }
        foreach (var entry in Db.ChangeTracker.Entries<TableEntity>())
        {
            var needed = Needed(entry.State);
            if (needed == TablePermission.None || Db.Approved.TryGetValue(entry.Entity, out var approved) && approved.HasFlag(needed)) continue;
            var table = TableOf(entry.Entity.GetType());
            if (table is not null && !IsPlatform(table) && (Granted(table.ClrType) & needed) != needed)
                Deny(table, needed);
            Db.Approved[entry.Entity] = Db.Approved.GetValueOrDefault(entry.Entity) | needed;
        }
    }

    /// <summary>Closes the frame, checking what the code changed. Not called when the code throws: the unit of work is rolled back.</summary>
    public void Leave()
    {
        Check();
        Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Ambient.Value = _previous;
        CodeContext.Swap(_previousDeclared);
    }

    /// <summary>Accepts all pending changes in the context (made by the platform, which already checked them).</summary>
    public static void Approve(PlatformDbContext db)
    {
        foreach (var entry in db.ChangeTracker.Entries<TableEntity>())
            if (Needed(entry.State) is var needed and not TablePermission.None)
                db.Approved[entry.Entity] = db.Approved.GetValueOrDefault(entry.Entity) | needed;
    }

    private static TablePermission Needed(EntityState state) => state switch
    {
        EntityState.Added => TablePermission.Insert,
        EntityState.Modified => TablePermission.Modify,
        EntityState.Deleted => TablePermission.Delete,
        _ => TablePermission.None,
    };

    /// <summary>A table class's table; a companion's is its base table.</summary>
    private TableMetadata? TableOf(Type type) => Db.Metadata.FindTable(type) is { } table ? table.Extends ?? table : null;

    private static bool IsPlatform(TableMetadata table) => table.Extension.Id.StartsWith("dotfoundry.", StringComparison.Ordinal);

    private static void Deny(TableMetadata table, TablePermission permission)
        => throw new PermissionDeniedException(T("You do not have {0} permission on table '{1}'.", string.Join(", ", Single.Where(p => permission.HasFlag(p)).Select(p => T(p.ToString().ToLowerInvariant()))), table.Caption));
}
