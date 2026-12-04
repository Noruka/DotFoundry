using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Security;

/// <summary>
/// Declares a <see cref="PermissionSetDefinition"/> class as a permission set installed with the extension. The platform
/// creates or updates it on install (it is a system set: not editable by hand) and the administrator assigns it to roles
/// like any other.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class PermissionSetAttribute(string code, string name) : Attribute
{
    /// <summary>Code unique in the platform, in uppercase (<c>ACME-SALES</c>).</summary>
    public string Code { get; } = code;

    public string Name { get; } = name;
}

/// <summary>A permission set declared in code; <c>Build</c> states which tables and pages it covers.</summary>
public abstract class PermissionSetDefinition
{
    protected abstract void Build(PermissionSetBuilder permissions);

    /// <summary>Runs <c>Build</c> and returns the declaration; called by the metadata compiler.</summary>
    public PermissionSetLayout BuildLayout()
    {
        var builder = new PermissionSetBuilder();
        Build(builder);
        return builder.ToLayout();
    }
}

public sealed class PermissionSetBuilder
{
    private readonly List<(Type Table, TablePermission Permission)> _tables = [];
    private readonly List<(Type Table, TablePermission Permission)> _indirect = [];
    private readonly List<Type> _pages = [];
    private readonly List<Type> _reports = [];
    private TablePermission _allTables;
    private bool _allPages;
    private bool _allReports;

    internal PermissionSetBuilder() { }

    /// <summary>Permissions on a table (of this extension or of one it depends on).</summary>
    public PermissionSetBuilder Table<TEntity>(TablePermission permission) where TEntity : TableEntity => Table(typeof(TEntity), permission);

    public PermissionSetBuilder Table(Type entityType, TablePermission permission) { _tables.Add((entityType, permission)); return this; }

    /// <summary>
    /// <b>Indirect</b> permissions on a table: they only apply inside code that declares them with
    /// <see cref="IndirectPermissionAttribute"/> (for example, creating entries when posting), never from the page or the
    /// API. Direct permissions from <see cref="Table{TEntity}"/> already include them.
    /// </summary>
    public PermissionSetBuilder Indirect<TEntity>(TablePermission permission) where TEntity : TableEntity => Indirect(typeof(TEntity), permission);

    public PermissionSetBuilder Indirect(Type entityType, TablePermission permission) { _indirect.Add((entityType, permission)); return this; }

    /// <summary>Permission to run (open) a page.</summary>
    public PermissionSetBuilder Page<TPage>() where TPage : PageDefinition => Page(typeof(TPage));

    public PermissionSetBuilder Page(Type pageType) { _pages.Add(pageType); return this; }

    /// <summary>Permission to run a report; its data is read with the table permissions of whoever runs it.</summary>
    public PermissionSetBuilder Report<TReport>() where TReport : Reports.ReportBase => Report(typeof(TReport));

    public PermissionSetBuilder Report(Type reportType) { _reports.Add(reportType); return this; }

    /// <summary>Run all reports of the extension that declares the set.</summary>
    public PermissionSetBuilder AllReports() { _allReports = true; return this; }

    /// <summary>Permissions on all tables of the extension that declares the set.</summary>
    public PermissionSetBuilder AllTables(TablePermission permission) { _allTables |= permission; return this; }

    /// <summary>Run all pages of the extension that declares the set.</summary>
    public PermissionSetBuilder AllPages() { _allPages = true; return this; }

    internal PermissionSetLayout ToLayout() => new(_tables.Select(t => new PermissionTableEntry(t.Table, t.Permission)).ToList(), _pages, _allTables, _allPages)
    {
        Reports = _reports,
        AllReports = _allReports,
        IndirectTables = _indirect.Select(t => new PermissionTableEntry(t.Table, t.Permission)).ToList(),
    };
}

public sealed record PermissionTableEntry(Type EntityType, TablePermission Permission);

/// <summary>Result of a permission set's <c>Build</c>.</summary>
public sealed record PermissionSetLayout(IReadOnlyList<PermissionTableEntry> Tables, IReadOnlyList<Type> Pages, TablePermission AllTables, bool AllPages)
{
    /// <summary>The reports the set allows running.</summary>
    public IReadOnlyList<Type> Reports { get; init; } = [];

    /// <summary>All reports of the extension.</summary>
    public bool AllReports { get; init; }

    /// <summary>The indirect permissions per table.</summary>
    public IReadOnlyList<PermissionTableEntry> IndirectTables { get; init; } = [];
}
