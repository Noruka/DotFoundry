namespace DotFoundry.Tables;

/// <summary>
/// Marks a class as a platform table. <paramref name="name"/> is the physical table name in PostgreSQL (snake_case) and
/// its stable identifier (there is no separate id): the class is the human name and can be renamed freely; changing the
/// physical name is a destructive change that goes through <see cref="ObsoletedAttribute"/> and an upgrade step. The
/// analyzer fills it in from the class name; write it by hand only for a different name.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class TableAttribute(string name) : Attribute
{
    /// <summary>Physical table name in PostgreSQL.</summary>
    public string Name { get; } = name;

    /// <summary>
    /// Per-company data. With <c>true</c> (the default) each company in the environment sees only its own rows: the
    /// framework adds the system column <c>company_name</c>, puts it in the primary key and filters every query by the
    /// current company. With <c>false</c> the table is shared by all companies in the environment (a platform setup
    /// table, the list of companies itself).
    /// </summary>
    public bool DataPerCompany { get; init; } = true;

    /// <summary>
    /// Where the rows live. <see cref="TableType.Normal"/> (the default) is a PostgreSQL table.
    /// <see cref="TableType.Virtual"/> has no table in the environment database: its rows are provided and saved by a
    /// <see cref="TableSource{TEntity}"/> registered in the services (platform users, control plane environments,
    /// Hangfire jobs, an external API) and its pages are normal pages. A virtual table is shared by all companies.
    /// </summary>
    public TableType Type { get; init; }

    /// <summary>
    /// Whether "Copy company" copies the table's rows to the new company. Yes by default; <c>false</c> leaves the table
    /// empty in the copy (log entries, queues, user inboxes). Only meaningful on a per-company table (<c>DF0258</c>).
    /// </summary>
    public bool CopyWithCompany { get; init; } = true;

    /// <summary>
    /// The list opened by clicking a FlowField that sums, counts or looks up this table (drill-down), filtered by the
    /// FlowField's filters. Without it, the table's first list. Must be a <c>ListPage</c> of this table (<c>DF0141</c>).
    /// </summary>
    public Type? DrillDownPage { get; init; }

    /// <summary>
    /// The list of the "Select from full list" dialog for a field related to this table. Without it,
    /// <see cref="DrillDownPage"/>, and without both, the table's first list. Must be a <c>ListPage</c> of this table
    /// (<c>DF0142</c>).
    /// </summary>
    public Type? LookupPage { get; init; }

    private bool? _allowRename;

    /// <summary>
    /// Whether the key of a saved row can be changed (rename). Yes by default: the card lets the user edit the key and
    /// the rows that reference it change with it. A virtual table, a setup table or a table with an auto-increment key
    /// is never renamed (<c>DF0184</c> if requested).
    /// </summary>
    public bool AllowRename { get => _allowRename ?? true; init => _allowRename = value; }

    /// <summary>
    /// Whether <see cref="AllowRename"/> was set in the attribute (to warn about a <c>true</c> that cannot be honored).
    /// </summary>
    internal bool AllowRenameDeclared => _allowRename.HasValue;
}

/// <summary>Where a table's rows live.</summary>
public enum TableType
{
    /// <summary>A PostgreSQL table in the environment database.</summary>
    Normal,
    /// <summary>No table: the rows come from a <see cref="TableSource{TEntity}"/>.</summary>
    Virtual,
}
