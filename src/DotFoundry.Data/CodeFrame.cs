using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Metadata;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Data;

/// <summary>
/// Los permisos con los que corre el código de una extensión (03/12/2026, punto 1.1 del repaso y auditoría S-02): quien actúa
/// (<see cref="IPermissions"/>) más los permisos indirectos que declara el punto de entrada con
/// <see cref="IndirectPermissionAttribute"/>. La plataforma abre un marco al llamar a una acción, un suscriptor, un job, un paso
/// de instalación o un gancho de tabla, y lo cierra al volver. Un marco anidado sustituye al de fuera, no lo suma: cuenta el
/// código que hace la operación.
/// <list type="bullet">
/// <item><b>Lecturas</b>: <see cref="DataContext.Query{TEntity}()"/> (y lo que se apoya en ella: <c>FindAsync</c>, <c>GetAsync</c>,
/// <c>SetupAsync</c>) exige leer la tabla al momento.</item>
/// <item><b>Escrituras</b>: lo pendiente del <c>ChangeTracker</c> (añadido → insertar, cambiado → modificar, borrado → borrar) se
/// comprueba al cerrar el marco, al abrir uno anidado (con el de fuera) y en <see cref="DataContext.SaveChangesAsync"/>. Un
/// cambio aprobado no se vuelve a comprobar en la misma unidad de trabajo; lo pendiente al abrir el primer marco es de la
/// plataforma (<c>TableService</c> ya lo comprobó) y se da por bueno.</item>
/// </list>
/// Las tablas de la plataforma (extensiones <c>dotfoundry.*</c>: series, archivos, registro de cambios…) no pasan por aquí: las
/// protege el servicio que las usa. Una tabla compañera (<see cref="TableExtension"/>) usa los permisos de su tabla base.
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

    /// <summary>El marco en curso, o null fuera de código de extensión.</summary>
    public static CodeFrame? Current => Ambient.Value;

    public PlatformDbContext Db { get; }
    public IPermissions Permissions { get; }

    /// <summary>Los permisos indirectos que declara el punto de entrada, por clase de tabla.</summary>
    public IReadOnlyDictionary<Type, TablePermission> Declared { get; }

    /// <summary>
    /// Abre un marco para el código de <paramref name="entry"/> (un método o una clase; se suman los de la clase y el método).
    /// Sin <paramref name="permissions"/> (pruebas sin seguridad) no hay comprobaciones. Lo pendiente hasta ahora se comprueba con el
    /// marco de fuera o, si no hay, se da por bueno. Sin <c>async</c>: el marco tiene que ser el actual en quien llama.
    /// </summary>
    public static CodeFrame? Enter(PlatformDbContext db, IPermissions? permissions, params MemberInfo?[] entry)
    {
        if (permissions is null) return null;
        var outer = Ambient.Value;
        if (outer is not null && outer.Db == db) outer.Check();
        else Approve(db);
        return new CodeFrame(db, permissions, DeclaredBy(entry));
    }

    /// <summary>Un marco para los ganchos de una tabla, con los permisos de quien actúa en el marco en curso (si lo hay sobre ese contexto).</summary>
    public static CodeFrame? EnterTable(PlatformDbContext db, Type tableType)
        => Ambient.Value is { } outer && outer.Db == db ? Enter(db, outer.Permissions, tableType) : null;

    /// <summary>Lo declarado con <see cref="IndirectPermissionAttribute"/> en esos miembros (el método y su clase), sumado por tabla.</summary>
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

    /// <summary>Lo que el marco permite en la tabla: lo directo más lo indirecto que también declara el código.</summary>
    public TablePermission Granted(Type tableType)
    {
        var granted = TablePermission.None;
        foreach (var permission in Single)
            if (Permissions.Can(tableType, permission)) granted |= permission;
        return granted | (Permissions.Indirect(tableType) & Declared.GetValueOrDefault(tableType));
    }

    private static readonly TablePermission[] Single = [TablePermission.Read, TablePermission.Insert, TablePermission.Modify, TablePermission.Delete];

    /// <summary>Exige un permiso sobre una tabla ya, con este marco (una lectura).</summary>
    public void Require(Type entityType, TablePermission permission)
    {
        if (Permissions.IsSuper) return;
        var table = TableOf(entityType);
        if (table is null || IsPlatform(table)) return;
        // Una consulta se lee leyendo sus tablas (03/12/2026): el permiso, directo o indirecto, es el de cada una.
        if (table.Query is { } query)
        {
            foreach (var source in query.Sources) Require(source.ClrType, TablePermission.Read);
            return;
        }
        if ((Granted(table.ClrType) & permission) != permission)
            Deny(table, permission);
    }

    /// <summary>Comprueba lo pendiente del contexto con este marco y lo da por bueno.</summary>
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

    /// <summary>Cierra el marco comprobando lo que cambió el código. Con una excepción del código no se llama: la unidad de trabajo se deshace.</summary>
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

    /// <summary>Da por bueno todo lo pendiente del contexto (lo hizo la plataforma, que ya comprobó).</summary>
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

    /// <summary>La tabla de una clase; la de una compañera es su tabla base.</summary>
    private TableMetadata? TableOf(Type type) => Db.Metadata.FindTable(type) is { } table ? table.Extends ?? table : null;

    private static bool IsPlatform(TableMetadata table) => table.Extension.Id.StartsWith("dotfoundry.", StringComparison.Ordinal);

    private static void Deny(TableMetadata table, TablePermission permission)
        => throw new PermissionDeniedException(T("You do not have {0} permission on table '{1}'.", string.Join(", ", Single.Where(p => permission.HasFlag(p)).Select(p => T(p.ToString().ToLowerInvariant()))), table.Caption));
}
