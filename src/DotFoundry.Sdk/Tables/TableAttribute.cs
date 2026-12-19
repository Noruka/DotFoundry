namespace DotFoundry.Tables;

/// <summary>
/// Table options, and a physical name other than the default. A class deriving from <see cref="TableEntity"/> is a table
/// without any attribute: its name in PostgreSQL is the class name in snake_case (<c>SalesLine</c> → <c>sales_line</c>),
/// inside the extension's own schema. The physical name is the table's stable identifier, so renaming a class without
/// a name here renames the table, which the platform rejects as a destructive change on install; to rename a class that
/// already has data, keep the old name with <c>[Table("old_name")]</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class TableAttribute : Attribute
{
    /// <summary>Table options with the default physical name (the class name in snake_case).</summary>
    public TableAttribute() { }

    /// <summary>Gives the table the physical name <paramref name="name"/> (snake_case).</summary>
    public TableAttribute(string name) => Name = name;

    /// <summary>Physical table name in PostgreSQL; <c>null</c> for the default one.</summary>
    public string? Name { get; }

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
