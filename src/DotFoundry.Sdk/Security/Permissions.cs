using DotFoundry.Tables;

namespace DotFoundry.Security;

/// <summary>
/// Permisos sobre una tabla (Read, Insert, Modify, Delete).
/// Se combinan como banderas: <c>TablePermission.Read | TablePermission.Modify</c>.
/// </summary>
[Flags]
public enum TablePermission
{
    None = 0,
    Read = 1,
    Insert = 2,
    Modify = 4,
    Delete = 8,
    All = Read | Insert | Modify | Delete,
}

/// <summary>
/// Lo que el código de una extensión puede preguntar sobre quién actúa: si puede leer o escribir una tabla y si puede
/// ejecutar una página. Es el punto de extensión para las acciones de página: una acción que borra o cambia datos
/// llama a <see cref="Require(Type, TablePermission)"/> antes de hacerlo y el framework muestra el error al usuario.
/// La plataforma lo evalúa con los conjuntos de permisos asignados a los roles del usuario o del cliente M2M; un
/// administrador (conjunto SUPER) lo puede todo. Se resuelve por inyección de dependencias en cualquier ámbito.
/// </summary>
public interface IPermissions
{
    /// <summary>¿Tiene todos los permisos pedidos sobre la tabla? <paramref name="entityType"/> es la clase de la tabla.</summary>
    bool Can(Type entityType, TablePermission permission);

    /// <summary>¿Puede ejecutar (abrir) la página? <paramref name="pageType"/> es la clase de la página.</summary>
    bool CanRun(Type pageType);

    /// <summary>
    /// ¿Puede ejecutar el informe? <paramref name="reportType"/> es la clase del informe (13/11/2026). Por defecto, lo mismo que
    /// una página; la seguridad de la plataforma lo evalúa con las entradas de tipo informe de los conjuntos de permisos.
    /// </summary>
    bool CanRunReport(Type reportType) => CanRun(reportType);

    /// <summary>
    /// Los permisos <b>indirectos</b> sobre la tabla (03/12/2026): los que sus conjuntos de permisos le dan solo para el código
    /// que los declara con <see cref="IndirectPermissionAttribute"/>. Sin seguridad, ninguno.
    /// </summary>
    TablePermission Indirect(Type entityType) => TablePermission.None;

    /// <summary>
    /// Lo que el código que corre ahora mismo puede hacer en la tabla: los permisos directos más los indirectos que declara
    /// el punto de entrada en curso (la acción, el suscriptor, el job…). Fuera de código de extensión, solo los directos.
    /// </summary>
    TablePermission Effective(Type entityType)
    {
        var direct = TablePermission.None;
        foreach (var permission in new[] { TablePermission.Read, TablePermission.Insert, TablePermission.Modify, TablePermission.Delete })
            if (Can(entityType, permission)) direct |= permission;
        return direct | (Indirect(entityType) & CodeContext.Declared(entityType));
    }

    /// <summary>¿Tiene todos los permisos sobre todo? (conjunto SUPER o rol de administrador).</summary>
    bool IsSuper { get; }

    /// <summary>Como <see cref="Can(Type, TablePermission)"/>, pero lanza <see cref="PermissionDeniedException"/> si falta alguno.</summary>
    void Require(Type entityType, TablePermission permission);

    /// <summary>Como <see cref="CanRun"/>, pero lanza <see cref="PermissionDeniedException"/> si no puede.</summary>
    void RequireRun(Type pageType);
}

/// <summary>Extensiones genéricas de <see cref="IPermissions"/> para escribir <c>permissions.Can&lt;Customer&gt;(TablePermission.Delete)</c>.</summary>
public static class PermissionsExtensions
{
    public static bool Can<TEntity>(this IPermissions permissions, TablePermission permission) where TEntity : TableEntity
        => permissions.Can(typeof(TEntity), permission);

    public static void Require<TEntity>(this IPermissions permissions, TablePermission permission) where TEntity : TableEntity
        => permissions.Require(typeof(TEntity), permission);
}

/// <summary>
/// Los permisos indirectos que declara el código que corre ahora (03/12/2026). Lo mantiene la plataforma al entrar y salir
/// del código de una extensión; una extensión solo lo lee a través de <see cref="IPermissions.Effective"/>.
/// </summary>
public static class CodeContext
{
    private static readonly AsyncLocal<IReadOnlyDictionary<Type, TablePermission>?> Current = new();

    /// <summary>Lo declarado sobre la tabla por el punto de entrada en curso.</summary>
    public static TablePermission Declared(Type entityType) => Current.Value?.GetValueOrDefault(entityType) ?? TablePermission.None;

    /// <summary>Lo declarado por el punto de entrada en curso, o null fuera de código de extensión.</summary>
    public static IReadOnlyDictionary<Type, TablePermission>? Declarations => Current.Value;

    /// <summary>Cambia lo declarado y devuelve lo anterior, para restaurarlo (uso de la plataforma).</summary>
    internal static IReadOnlyDictionary<Type, TablePermission>? Swap(IReadOnlyDictionary<Type, TablePermission>? declared)
    {
        var previous = Current.Value;
        Current.Value = declared;
        return previous;
    }
}

/// <summary>Quien actúa no tiene permiso para lo que intenta. La UI lo muestra como un error de negocio, sin traza.</summary>
public sealed class PermissionDeniedException(string message) : PlatformException(message);
