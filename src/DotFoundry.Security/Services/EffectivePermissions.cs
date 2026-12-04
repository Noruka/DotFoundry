using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// Los permisos de un conjunto de roles, ya sumados: por tabla (<c>esquema.tabla</c>) las banderas de
/// <see cref="TablePermission"/>, por página (nombre del tipo) si se ejecuta, y los comodines <c>*</c>. Es inmutable y
/// se cachea por combinación de roles.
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

    /// <summary>Sin ningún permiso: quien no tiene roles o no está autenticado.</summary>
    public static EffectivePermissions None { get; } = new([], [], TablePermission.None, false);

    /// <summary>Todos los permisos: el conjunto SUPER.</summary>
    public static EffectivePermissions Super { get; } = new([], [], TablePermission.All, true, anyReport: true);

    /// <summary>Permisos sobre todas las tablas (entrada <c>*</c>).</summary>
    public TablePermission AnyTable { get; }

    /// <summary>Ejecuta todas las páginas (entrada <c>*</c>).</summary>
    public bool AnyPage { get; }

    /// <summary>Ejecuta todos los informes (entrada <c>*</c> de tipo informe).</summary>
    public bool AnyReport { get; }

    public bool IsSuper => AnyTable == TablePermission.All && AnyPage;

    /// <summary>Suma las entradas de todos los conjuntos dados (la unión: cualquier conjunto que lo conceda basta).</summary>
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

    /// <summary>Los permisos indirectos sobre una tabla (03/12/2026): los suyos más los de la entrada <c>*</c>. Lo directo los incluye.</summary>
    public TablePermission Indirect(string tableName)
        => Table(tableName) | _indirect.GetValueOrDefault(tableName) | _indirect.GetValueOrDefault(SecurityDefaults.AnyObject);

    /// <summary>Los permisos sobre una tabla: los suyos más los del comodín.</summary>
    public TablePermission Table(string tableName) => AnyTable | _tables.GetValueOrDefault(tableName);

    public bool Can(string tableName, TablePermission permission) => (Table(tableName) & permission) == permission;

    public bool CanRun(string pageName) => AnyPage || _pages.Contains(pageName);

    /// <summary>Si ejecuta el informe (nombre completo de su tipo).</summary>
    public bool CanRunReport(string reportName) => AnyReport || _reports.Contains(reportName);
}
