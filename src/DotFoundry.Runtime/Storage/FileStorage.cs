using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Files;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Security;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Storage;

/// <summary>
/// Los archivos de la sesión (<see cref="IFileStorage"/>): la fila en <c>dotfoundry.stored_file</c> de la empresa actual y los
/// bytes en el almacén bajo el prefijo del entorno. Dentro de código de extensión (una acción, un suscriptor, un job), la
/// fila va en su transacción; fuera, en una propia. El objeto se sube antes de guardar la fila y se borra después de
/// quitarla: si algo falla entre medias queda un objeto sin fila, que la limpieza borra.
/// </summary>
public sealed class FileStorage(IDbContextFactory<PlatformDbContext> factory, IBlobStore blobs, StorageOptions options, string environmentDatabase,
    IPermissions? permissions = null, DotFoundry.Extensions.ICurrentUser? user = null) : IFileStorage
{
    private readonly IPermissions _permissions = permissions ?? AllowAllPermissions.Instance;

    /// <summary>Dirección de descarga de los archivos en la aplicación.</summary>
    public const string DownloadPath = "/files";

    /// <summary>Prefijo de los objetos de un entorno: copiar o borrar el entorno copia o vacía este prefijo.</summary>
    public static string EnvironmentPrefix(string database) => $"env/{database}/";

    /// <summary>Clave del objeto de un archivo, relativa al almacén.</summary>
    public static string KeyOf(string database, Guid id) => $"{EnvironmentPrefix(database)}files/{id:N}";

    public string DownloadUrl(Guid id) => $"{DownloadPath.TrimStart('/')}/{id}";

    /// <summary>Tamaño máximo de una subida, para que la UI lo limite antes de leer el archivo.</summary>
    public long MaxFileSize => options.MaxFileSize;

    public async Task<StoredFileInfo> SaveAsync(string fileName, string? contentType, Stream content, Type? table = null, string? field = null, CancellationToken cancellationToken = default)
    {
        string? tableName = null;
        if (table is not null)
        {
            var metadata = await ModelTableAsync(table, cancellationToken);
            if (!_permissions.Can(metadata.ClrType, TablePermission.Insert) && !_permissions.Can(metadata.ClrType, TablePermission.Modify))
                throw new PermissionDeniedException(T("You do not have permission to change {0}.", metadata.Caption));
            if (field is not null && metadata.FindField(field) is not { IsMedia: true })
                throw new PlatformException($"'{field}' is not a [Media] field of {metadata.Caption}.");
            tableName = metadata.QualifiedName;
        }
        return await StoreAsync(new StoredFile { TableName = tableName, FieldName = table is null ? null : field }, fileName, contentType, content, cancellationToken);
    }

    public async Task<StoredFileInfo> AttachAsync(TableEntity record, string fileName, string? contentType, Stream content, CancellationToken cancellationToken = default)
    {
        var table = await ModelTableAsync(record.GetType(), cancellationToken);
        _permissions.Require(table.ClrType, TablePermission.Modify);
        if (record.SystemId == Guid.Empty)
            throw new PlatformException(T("Save the {0} before attaching files to it.", table.Caption));
        return await StoreAsync(new StoredFile { TableName = table.QualifiedName, RecordId = record.SystemId }, fileName, contentType, content, cancellationToken);
    }

    public async Task<IReadOnlyList<StoredFileInfo>> AttachmentsAsync(TableEntity record, CancellationToken cancellationToken = default)
    {
        var table = await ModelTableAsync(record.GetType(), cancellationToken);
        _permissions.Require(table.ClrType, TablePermission.Read);
        return await ReadAsync(async context => (await context.Set<StoredFile>().AsNoTracking()
            .Where(f => f.RecordId == record.SystemId && f.TableName == table.QualifiedName)
            .OrderBy(f => f.SystemCreatedAt).ThenBy(f => f.FileName)
            .ToListAsync(cancellationToken)).Select(f => f.ToInfo()).ToList(), cancellationToken);
    }

    public async Task<StoredFileInfo?> FindAsync(Guid id, CancellationToken cancellationToken = default)
        => (await FindRowAsync(id, cancellationToken))?.ToInfo();

    public async Task<Stream> OpenReadAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var row = await FindRowAsync(id, cancellationToken) ?? throw new PlatformException(T("The file does not exist."));
        await RequireAsync(row, TablePermission.Read, cancellationToken);
        return await blobs.OpenReadAsync(KeyOf(environmentDatabase, row.Id), cancellationToken)
            ?? throw new PlatformException(T("The content of '{0}' is missing from the storage.", row.FileName));
    }

    /// <summary>
    /// Lo que necesita la dirección de descarga: el archivo y, según el almacén, un enlace firmado al que redirigir o su
    /// contenido. Null si no existe en la empresa de la sesión; <see cref="PermissionDeniedException"/> si no se puede leer.
    /// </summary>
    public async Task<FileDownload?> DownloadAsync(Guid id, CancellationToken cancellationToken = default)
        => await DownloadAsync(id, inline: false, cancellationToken);

    /// <summary>
    /// Como <see cref="DownloadAsync(Guid, CancellationToken)"/>; con <paramref name="inline"/> y un archivo que se puede
    /// previsualizar (<see cref="FilePreviews.CanPreview"/>), para verlo en el navegador. Lo demás se descarga siempre.
    /// </summary>
    public async Task<FileDownload?> DownloadAsync(Guid id, bool inline, CancellationToken cancellationToken = default)
    {
        var row = await FindRowAsync(id, cancellationToken);
        if (row is null) return null;
        await RequireAsync(row, TablePermission.Read, cancellationToken);
        inline = inline && FilePreviews.CanPreview(row.ContentType);
        var key = KeyOf(environmentDatabase, row.Id);
        if (blobs.DownloadUri(key, row.FileName, row.ContentType, inline) is { } link)
            return new FileDownload(row.ToInfo(), link, null, inline);
        var content = await blobs.OpenReadAsync(key, cancellationToken);
        return content is null ? null : new FileDownload(row.ToInfo(), null, content, inline);
    }

    /// <summary>La dirección para ver el archivo en el navegador (un PDF o una imagen), relativa a la base del entorno.</summary>
    public string PreviewUrl(Guid id) => $"{DownloadUrl(id)}?inline=1";

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (ExtensionExecution.Current is { } execution)
        {
            // En la transacción del código de extensión: el objeto lo borra la limpieza si la transacción se confirma.
            if (await execution.Db.Set<StoredFile>().FirstOrDefaultAsync(f => f.Id == id, cancellationToken) is { } tracked)
            {
                await RequireAsync(tracked, TablePermission.Modify, cancellationToken);
                execution.Db.Remove(tracked);
            }
            return;
        }
        var deleted = false;
        await UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var row = await context.Set<StoredFile>().FirstOrDefaultAsync(f => f.Id == id, cancellationToken);
            if (row is null) return;
            await RequireAsync(row, TablePermission.Modify, cancellationToken, context);
            context.Remove(row);
            deleted = true;
        }, cancellationToken);
        if (deleted)
            await blobs.DeleteAsync(KeyOf(environmentDatabase, id), cancellationToken);
    }

    private async Task<StoredFileInfo> StoreAsync(StoredFile row, string fileName, string? contentType, Stream content, CancellationToken cancellationToken)
    {
        await UploadAsync(blobs, options.MaxFileSize, environmentDatabase, row, fileName, contentType, content, cancellationToken);
        if (ExtensionExecution.Current is { } execution)
        {
            execution.Db.Add(row);
            await execution.Db.SaveChangesAsync(cancellationToken);
        }
        else
            await UnitOfWorkScope.RunAsync(factory, context =>
            {
                context.Add(row);
                return Task.CompletedTask;
            }, cancellationToken);
        return row.ToInfo();
    }

    /// <summary>
    /// Sube el contenido al almacén para la fila <paramref name="row"/> (le pone id, nombre, tipo, tamaño y huella) sin
    /// guardarla: quien llama la añade a su contexto. La usa también la bandeja de correo para los adjuntos (03/12/2026).
    /// </summary>
    public static async Task UploadAsync(IBlobStore blobs, long maxFileSize, string database, StoredFile row, string fileName, string? contentType, Stream content, CancellationToken cancellationToken)
    {
        row.Id = Guid.CreateVersion7();
        row.FileName = CleanName(fileName);
        row.ContentType = string.IsNullOrWhiteSpace(contentType) ? ContentTypes.For(row.FileName) : contentType.Trim();
        // Se copia a un temporal calculando la huella y el tamaño: S3 necesita la longitud y el original puede no ser buscable.
        var temporary = Path.GetTempFileName();
        try
        {
            await using var buffer = new FileStream(temporary, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var chunk = new byte[81920];
            long size = 0;
            int read;
            while ((read = await content.ReadAsync(chunk, cancellationToken)) > 0)
            {
                size += read;
                if (size > maxFileSize)
                    throw new PlatformException(T("'{0}' is larger than the maximum of {1} MB.", row.FileName, maxFileSize / (1024 * 1024)));
                hash.AppendData(chunk, 0, read);
                await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
            }
            row.Size = size;
            row.Sha256 = Convert.ToHexStringLower(hash.GetHashAndReset());
            buffer.Position = 0;
            await blobs.PutAsync(KeyOf(database, row.Id), buffer, size, row.ContentType, cancellationToken);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private Task<StoredFile?> FindRowAsync(Guid id, CancellationToken cancellationToken)
        => ReadAsync(context => context.Set<StoredFile>().AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, cancellationToken), cancellationToken);

    private async Task<T> ReadAsync<T>(Func<PlatformDbContext, Task<T>> query, CancellationToken cancellationToken)
    {
        if (ExtensionExecution.Current is { } execution)
            return await query(execution.Db);
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        return await query(context);
    }

    private async Task<TableMetadata> ModelTableAsync(Type type, CancellationToken cancellationToken)
    {
        var model = await ReadAsync(context => Task.FromResult(context.Metadata), cancellationToken);
        var table = model.FindTable(type) ?? throw new PlatformException($"{type.Name} is not a table of the environment.");
        return table.Extends ?? table;
    }

    /// <summary>Un archivo de una tabla exige ese permiso sobre ella; uno suelto, solo la sesión.</summary>
    private async Task RequireAsync(StoredFile row, TablePermission permission, CancellationToken cancellationToken, PlatformDbContext? context = null)
    {
        // Un archivo sin fila (lo que sube una acción o el código de una extensión sin enlazarlo): solo quien lo subió o
        // quien lo puede todo (auditoría S-16, 03/12/2026). Antes lo abría cualquiera que conociera su id.
        if (row.TableName is null)
        {
            if (_permissions.IsSuper || user is { UserId: var id } && id != Guid.Empty && id == row.SystemCreatedBy) return;
            throw new PermissionDeniedException(permission == TablePermission.Read ? T("You do not have permission to read '{0}'.", row.FileName) : T("You do not have permission to change '{0}'.", row.FileName));
        }
        var model = context?.Metadata ?? await ReadAsync(c => Task.FromResult(c.Metadata), cancellationToken);
        // Si la tabla ya no está instalada solo lo puede tocar quien lo puede todo.
        var table = model.Tables.FirstOrDefault(t => !t.IsExtension && t.QualifiedName == row.TableName);
        if (table is null ? !_permissions.IsSuper : !_permissions.Can(table.ClrType, permission))
            throw new PermissionDeniedException(permission == TablePermission.Read ? T("You do not have permission to read '{0}'.", row.FileName) : T("You do not have permission to change '{0}'.", row.FileName));
    }

    /// <summary>Solo el nombre (sin carpetas), sin caracteres de control y como mucho 250 caracteres conservando la extensión.</summary>
    private static string CleanName(string fileName)
    {
        var name = Path.GetFileName(fileName.Replace('\\', '/')).Trim();
        name = new string(name.Where(c => !char.IsControl(c)).ToArray());
        if (name.Length == 0) name = "file";
        if (name.Length > 250)
        {
            var extension = Path.GetExtension(name);
            name = name[..(250 - extension.Length)] + extension;
        }
        return name;
    }
}

/// <summary>Una descarga: el archivo y un enlace firmado al que redirigir o su contenido.</summary>
public sealed record FileDownload(StoredFileInfo File, Uri? Redirect, Stream? Content, bool Inline = false);

/// <summary>
/// Qué archivos se ven en el navegador sin descargarlos (13/11/2026): PDF e imágenes de mapa de bits. SVG, HTML y el resto
/// se descargan siempre, para no ejecutar en nuestro dominio contenido de un archivo subido.
/// </summary>
public static class FilePreviews
{
    private static readonly HashSet<string> Previewable = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/pdf", "image/png", "image/jpeg", "image/gif", "image/webp", "image/bmp", "image/avif",
    };

    public static bool CanPreview(string? contentType) => contentType is not null && Previewable.Contains(contentType.Split(';')[0].Trim());

    public static bool IsPdf(string? contentType) => string.Equals(contentType?.Split(';')[0].Trim(), "application/pdf", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Tipo de contenido por la extensión del nombre, cuando la subida no lo trae.</summary>
public static class ContentTypes
{
    private static readonly Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider Provider = new();

    public static string For(string fileName) => Provider.TryGetContentType(fileName, out var type) ? type : "application/octet-stream";
}

/// <summary>
/// Borra los adjuntos de las filas que se borran, en el mismo guardado (<see cref="IRecordAttachments"/>). Los objetos los
/// quita después la limpieza, cuando ya no tienen fila: si el guardado se revierte, siguen ahí.
/// </summary>
public sealed class StoredFileAttachments : IRecordAttachments
{
    public static readonly StoredFileAttachments Instance = new();

    public async Task OnDeletingAsync(PlatformDbContext context, IReadOnlyList<TableEntity> deleted, CancellationToken cancellationToken)
    {
        if (context.Metadata.FindTable(typeof(StoredFile)) is null) return;
        var ids = deleted.Where(e => e is not StoredFile).Select(e => e.SystemId).Distinct().ToList();
        if (ids.Count == 0) return;
        // Sin filtro de empresa: un registro de una tabla compartida puede tener adjuntos subidos desde varias empresas.
        var rows = await context.Set<StoredFile>().IgnoreQueryFilters()
            .Where(f => f.RecordId != null && ids.Contains(f.RecordId.Value))
            .ToListAsync(cancellationToken);
        context.RemoveRange(rows);
    }
}
