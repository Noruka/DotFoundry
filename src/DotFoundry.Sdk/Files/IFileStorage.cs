using DotFoundry.Tables;

namespace DotFoundry.Files;

/// <summary>
/// Los archivos del entorno (15/10/2026): adjuntos de un registro y archivos
/// de los campos <see cref="MediaAttribute"/>. Los bytes van al almacenamiento configurado (disco local o un servicio
/// compatible con S3), bajo el prefijo del entorno, así que copiar un entorno copia sus archivos y borrarlo los borra; la
/// fila de cada archivo (<c>dotfoundry.stored_file</c>) es de la empresa de la sesión. Se pide por inyección en una acción de
/// página, un suscriptor o un job; dentro de ellos, el alta y la baja forman parte de su transacción.
/// </summary>
public interface IFileStorage
{
    /// <summary>
    /// Guarda un archivo suelto, para asignarlo a un campo <see cref="MediaAttribute"/> (<c>cliente.Logo = archivo.Id</c>).
    /// <paramref name="table"/> y <paramref name="field"/> dicen de qué campo es: la descarga exige poder leer esa tabla y la
    /// limpieza lo borra cuando ninguna fila lo referencia. Sin ellos, cualquier usuario con sesión puede descargarlo.
    /// </summary>
    Task<StoredFileInfo> SaveAsync(string fileName, string? contentType, Stream content, Type? table = null, string? field = null, CancellationToken cancellationToken = default);

    /// <summary>Adjunta un archivo a un registro. Borrar el registro borra sus adjuntos.</summary>
    Task<StoredFileInfo> AttachAsync(TableEntity record, string fileName, string? contentType, Stream content, CancellationToken cancellationToken = default);

    /// <summary>Los adjuntos de un registro, del más antiguo al más reciente.</summary>
    Task<IReadOnlyList<StoredFileInfo>> AttachmentsAsync(TableEntity record, CancellationToken cancellationToken = default);

    /// <summary>Un archivo de la empresa de la sesión, o null si no existe.</summary>
    Task<StoredFileInfo?> FindAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Abre el contenido de un archivo para leerlo; <see cref="PlatformException"/> si no existe.</summary>
    Task<Stream> OpenReadAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Borra un archivo (un adjunto o el de un campo). Si no existe, no hace nada.</summary>
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>La dirección de descarga del archivo en la aplicación (<c>/files/{id}</c>): comprueba la sesión y los permisos.</summary>
    string DownloadUrl(Guid id);
}

/// <summary>Lo que se sabe de un archivo guardado: nombre, tipo, tamaño, huella SHA-256 y quién y cuándo lo subió.</summary>
public sealed record StoredFileInfo(Guid Id, string FileName, string ContentType, long Size, string Sha256, DateTimeOffset CreatedAt, Guid CreatedBy)
{
    /// <summary>Si es una imagen (por su tipo de contenido): la UI la previsualiza.</summary>
    public bool IsImage => ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
}
