namespace DotFoundry.Security;

/// <summary>Un usuario de la plataforma visto desde un entorno: su código, su nombre, su correo y su idioma (<c>es-ES</c>; null, el del navegador).</summary>
public sealed record PlatformUser(string Code, string Name, string? Email, string? Language = null);

/// <summary>
/// Los usuarios de la plataforma, para los campos <see cref="Tables.UserCodeAttribute"/>: buscarlos (el desplegable de la
/// ficha) y comprobar que un código existe. Los usuarios son de la plataforma, no del entorno.
/// </summary>
public interface IUserDirectory
{
    /// <summary>Usuarios cuyo código, nombre o correo contienen <paramref name="text"/> (todos si es vacío), por código.</summary>
    Task<IReadOnlyList<PlatformUser>> SearchAsync(string? text, int skip, int take, CancellationToken cancellationToken = default);

    /// <summary>El usuario con ese código (sin distinguir mayúsculas), o null.</summary>
    Task<PlatformUser?> FindAsync(string code, CancellationToken cancellationToken = default);
}
