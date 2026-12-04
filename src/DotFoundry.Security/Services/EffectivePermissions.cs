using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// The permissions of a set of roles, already combined: per table (<c>schema.table</c>) the
/// <see cref="TablePermission"/> flags, per page (type name) whether it runs, and the <c>*</c> wildcards. Immutable and
/// cached per role combination.
/// </summary>
public sealed class EffectivePermissions
{
    private readonly Dictionary<string, TablePermission> _tables;
    private readonly HashSet<string> _pages;
    private readonly HashSet<string> _reports;
    private Dictionary<string, TablePermission> _indirect = new(StringComparer.Ordinal);

    private EffectivePermissions(Dictionary<string, TablePermission> tables, HashSet<string> pages, TablePermission anyTable, bool anyPage, HashSet<string>? reports = null, bool anyReport = false)
    {
        _tables = tables;
        _pages = pages;
        _reports = reports ?? [];
        AnyTable = anyTable;
        AnyPage = anyPage;
        AnyReport = anyReport;
    }

    /// <summary>No permissions: someone without roles or not authenticated.</summary>
    public static EffectivePermissions None { get; } = new([], [], TablePermission.None, false);

    /// <summary>All permissions: the SUPER set.</summary>
    public static EffectivePermissions Super { get; } = new([], [], TablePermission.All, true, anyReport: true);

    /// <summary>Permissions on all tables (<c>*</c> entry).</summary>
    public TablePermission AnyTable { get; }

    /// <summary>Runs all pages (<c>*</c> entry).</summary>
    public bool AnyPage { get; }

    /// <summary>Runs all reports (<c>*</c> report entry).</summary>
    public bool AnyReport { get; }

    public bool IsSuper => AnyTable == TablePermission.All && AnyPage;

    /// <summary>Combines the entries of all given sets (the union: any set that grants it is enough).</summary>
    public static EffectivePermissions From(IEnumerable<PermissionSetEntry> entries)
    {
        var tables = new Dictionary<string, TablePermission>(StringComparer.Ordinal);
        var pages = new HashSet<string>(StringComparer.Ordinal);
        var reports = new HashSet<string>(StringComparer.Ordinal);
        var anyTable = TablePermission.None;
        var anyPage = false;
        var anyReport = false;
        var indirect = new Dictionary<string, TablePermission>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.ObjectType == PermissionObjectType.Table)
            {
                if (entry.ObjectName == SecurityDefaults.AnyObject)
                    anyTable |= entry.TablePermissions;
                else
                    tables[entry.ObjectName] = tables.GetValueOrDefault(entry.ObjectName) | entry.TablePermissions;
                if (entry.Indirect != TablePermission.None)
                    indirect[entry.ObjectName] = indirect.GetValueOrDefault(entry.ObjectName) | entry.Indirect;
            }
            else if (entry.Execute && entry.ObjectType == PermissionObjectType.Report)
            {
                if (entry.ObjectName == SecurityDefaults.AnyObject)
                    anyReport = true;
                else
                    reports.Add(entry.ObjectName);
            }
            else if (entry.Execute)
            {
                if (entry.ObjectName == SecurityDefaults.AnyObject)
                    anyPage = true;
                else
                    pages.Add(entry.ObjectName);
            }
        }
        return new EffectivePermissions(tables, pages, anyTable, anyPage, reports, anyReport) { _indirect = indirect };
    }

    /// <summary>
    /// The indirect permissions on a table: its own plus those of the <c>*</c> entry. Direct permissions include them.
    /// </summary>
    public TablePermission Indirect(string tableName)
        => Table(tableName) | _indirect.GetValueOrDefault(tableName) | _indirect.GetValueOrDefault(SecurityDefaults.AnyObject);

    /// <summary>The permissions on a table: its own plus the wildcard's.</summary>
    public TablePermission Table(string tableName) => AnyTable | _tables.GetValueOrDefault(tableName);

    public bool Can(string tableName, TablePermission permission) => (Table(tableName) & permission) == permission;

    public bool CanRun(string pageName) => AnyPage || _pages.Contains(pageName);

    /// <summary>Whether it runs the report (full type name).</summary>
    public bool CanRunReport(string reportName) => AnyReport || _reports.Contains(reportName);
}
