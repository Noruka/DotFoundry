using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Security;

/// <summary>
/// Declara una clase <see cref="PermissionSetDefinition"/> como conjunto de permisos que se instala con la extensión.
/// La plataforma lo crea o actualiza al instalar (es del sistema: no se edita a
/// mano) y el administrador lo asigna a roles como cualquier otro.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class PermissionSetAttribute(string code, string name) : Attribute
{
    /// <summary>Código único en la plataforma, en mayúsculas (<c>ACME-SALES</c>).</summary>
    public string Code { get; } = code;

    public string Name { get; } = name;
}

/// <summary>Un conjunto de permisos declarado en código; <c>Build</c> dice sobre qué tablas y páginas.</summary>
public abstract class PermissionSetDefinition
{
    protected abstract void Build(PermissionSetBuilder permissions);

    /// <summary>Ejecuta <c>Build</c> y devuelve lo declarado; lo llama el compilador de metadatos.</summary>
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

    /// <summary>Permisos sobre una tabla (de esta extensión o de una de la que depende).</summary>
    public PermissionSetBuilder Table<TEntity>(TablePermission permission) where TEntity : TableEntity => Table(typeof(TEntity), permission);

    public PermissionSetBuilder Table(Type entityType, TablePermission permission) { _tables.Add((entityType, permission)); return this; }

    /// <summary>
    /// Permisos <b>indirectos</b> sobre una tabla (03/12/2026): solo valen dentro del código que los declara con
    /// <see cref="IndirectPermissionAttribute"/> (registrar movimientos al contabilizar, por ejemplo), nunca desde la página
    /// ni desde la API. Lo directo de <see cref="Table{TEntity}"/> ya los incluye.
    /// </summary>
    public PermissionSetBuilder Indirect<TEntity>(TablePermission permission) where TEntity : TableEntity => Indirect(typeof(TEntity), permission);

    public PermissionSetBuilder Indirect(Type entityType, TablePermission permission) { _indirect.Add((entityType, permission)); return this; }

    /// <summary>Permiso de ejecutar (abrir) una página.</summary>
    public PermissionSetBuilder Page<TPage>() where TPage : PageDefinition => Page(typeof(TPage));

    public PermissionSetBuilder Page(Type pageType) { _pages.Add(pageType); return this; }

    /// <summary>Permiso de ejecutar un informe (13/11/2026); sus datos se leen con los permisos de tabla de quien lo ejecuta.</summary>
    public PermissionSetBuilder Report<TReport>() where TReport : Reports.ReportBase => Report(typeof(TReport));

    public PermissionSetBuilder Report(Type reportType) { _reports.Add(reportType); return this; }

    /// <summary>Ejecutar todos los informes de la extensión que declara el conjunto.</summary>
    public PermissionSetBuilder AllReports() { _allReports = true; return this; }

    /// <summary>Permisos sobre todas las tablas de la extensión que declara el conjunto.</summary>
    public PermissionSetBuilder AllTables(TablePermission permission) { _allTables |= permission; return this; }

    /// <summary>Ejecutar todas las páginas de la extensión que declara el conjunto.</summary>
    public PermissionSetBuilder AllPages() { _allPages = true; return this; }

    internal PermissionSetLayout ToLayout() => new(_tables.Select(t => new PermissionTableEntry(t.Table, t.Permission)).ToList(), _pages, _allTables, _allPages)
    {
        Reports = _reports,
        AllReports = _allReports,
        IndirectTables = _indirect.Select(t => new PermissionTableEntry(t.Table, t.Permission)).ToList(),
    };
}

public sealed record PermissionTableEntry(Type EntityType, TablePermission Permission);

/// <summary>Resultado de <c>Build</c> de un conjunto de permisos.</summary>
public sealed record PermissionSetLayout(IReadOnlyList<PermissionTableEntry> Tables, IReadOnlyList<Type> Pages, TablePermission AllTables, bool AllPages)
{
    /// <summary>Los informes que el conjunto deja ejecutar.</summary>
    public IReadOnlyList<Type> Reports { get; init; } = [];

    /// <summary>Todos los informes de la extensión.</summary>
    public bool AllReports { get; init; }

    /// <summary>Los permisos indirectos por tabla (03/12/2026).</summary>
    public IReadOnlyList<PermissionTableEntry> IndirectTables { get; init; } = [];
}
