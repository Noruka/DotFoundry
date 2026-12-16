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
/// The session's files (<see cref="IFileStorage"/>): the row in <c>dotfoundry.stored_file</c> of the current company and
/// the bytes under the environment prefix in the store the row records (new files go to the environment's current store). Inside extension code (an action, a subscriber, a job) the row
/// goes in its transaction; outside, in its own. The object is uploaded before the row is saved and deleted after the row
/// is removed: if something fails in between, an object without a row is left behind, which the cleanup deletes.
/// </summary>
public sealed class FileStorage(IDbContextFactory<PlatformDbContext> factory, EnvironmentFileStores stores,
    IPermissions? permissions = null, DotFoundry.Extensions.ICurrentUser? user = null) : IFileStorage
{
    private readonly IPermissions _permissions = permissions ?? AllowAllPermissions.Instance;

    /// <summary>Download path of files in the application.</summary>
    public const string DownloadPath = "/files";

    /// <summary>Object prefix of an environment: copying or deleting the environment copies or empties this prefix.</summary>
    public static string EnvironmentPrefix(string database) => $"env/{database}/";

    /// <summary>Object key of a file, relative to the store.</summary>
    public static string KeyOf(string database, Guid id) => $"{EnvironmentPrefix(database)}files/{id:N}";

    public string DownloadUrl(Guid id) => $"{DownloadPath.TrimStart('/')}/{id}";

    /// <summary>Maximum upload size, so the UI can enforce it before reading the file.</summary>
    public long MaxFileSize => stores.MaxFileSize;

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
        return await stores.ForFile(row.Storage).OpenReadAsync(stores.KeyOf(row.Id), cancellationToken)
            ?? throw new PlatformException(T("The content of '{0}' is missing from the storage.", row.FileName));
    }

    /// <summary>
    /// What the download endpoint needs: the file and, depending on the store, a signed link to redirect to or its
    /// content. Null if it does not exist in the session's company; <see cref="PermissionDeniedException"/> if it cannot be read.
    /// </summary>
    public async Task<FileDownload?> DownloadAsync(Guid id, CancellationToken cancellationToken = default)
        => await DownloadAsync(id, inline: false, cancellationToken);

    /// <summary>
    /// Same as <see cref="DownloadAsync(Guid, CancellationToken)"/>; with <paramref name="inline"/> and a previewable file
    /// (<see cref="FilePreviews.CanPreview"/>), for viewing it in the browser. Anything else is always downloaded.
    /// </summary>
    public async Task<FileDownload?> DownloadAsync(Guid id, bool inline, CancellationToken cancellationToken = default)
    {
        var row = await FindRowAsync(id, cancellationToken);
        if (row is null) return null;
        await RequireAsync(row, TablePermission.Read, cancellationToken);
        inline = inline && FilePreviews.CanPreview(row.ContentType);
        var key = stores.KeyOf(row.Id);
        var store = stores.ForFile(row.Storage);
        if (await store.DownloadUriAsync(key, row.FileName, row.ContentType, inline, cancellationToken) is { } link)
            return new FileDownload(row.ToInfo(), link, null, inline);
        var content = await store.OpenReadAsync(key, cancellationToken);
        return content is null ? null : new FileDownload(row.ToInfo(), null, content, inline);
    }

    /// <summary>The address for viewing the file in the browser (a PDF or an image), relative to the environment base.</summary>
    public string PreviewUrl(Guid id) => $"{DownloadUrl(id)}?inline=1";

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (ExtensionExecution.Current is { } execution)
        {
            // Inside the extension code's transaction: the cleanup deletes the object if the transaction commits.
            if (await execution.Db.Set<StoredFile>().FirstOrDefaultAsync(f => f.Id == id, cancellationToken) is { } tracked)
            {
                await RequireAsync(tracked, TablePermission.Modify, cancellationToken);
                execution.Db.Remove(tracked);
            }
            return;
        }
        string? deleted = null;
        await UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var row = await context.Set<StoredFile>().FirstOrDefaultAsync(f => f.Id == id, cancellationToken);
            if (row is null) return;
            await RequireAsync(row, TablePermission.Modify, cancellationToken, context);
            context.Remove(row);
            deleted = row.Storage;
        }, cancellationToken);
        if (deleted is not null)
            await stores.ForFile(deleted).DeleteAsync(stores.KeyOf(id), cancellationToken);
    }

    private async Task<StoredFileInfo> StoreAsync(StoredFile row, string fileName, string? contentType, Stream content, CancellationToken cancellationToken)
    {
        await UploadAsync(stores, stores.MaxFileSize, row, fileName, contentType, content, cancellationToken);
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
    /// Uploads the content to the environment's current store for <paramref name="row"/> (setting its id, name, type, size,
    /// hash and store) without saving it: the caller adds it to its context. The email outbox also uses it for attachments.
    /// </summary>
    public static async Task UploadAsync(EnvironmentFileStores stores, long maxFileSize, StoredFile row, string fileName, string? contentType, Stream content, CancellationToken cancellationToken)
    {
        row.Id = Guid.CreateVersion7();
        row.FileName = CleanName(fileName);
        row.ContentType = string.IsNullOrWhiteSpace(contentType) ? ContentTypes.For(row.FileName) : contentType.Trim();
        // Copied to a temporary file while computing the hash and size: S3 needs the length and the source may not be seekable.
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
            var (code, store) = await stores.ActiveAsync(cancellationToken);
            row.Storage = code;
            await store.PutAsync(stores.KeyOf(row.Id), buffer, size, row.ContentType, cancellationToken);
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

    /// <summary>A file attached to a table requires that permission on the table; a standalone file, only the session.</summary>
    private async Task RequireAsync(StoredFile row, TablePermission permission, CancellationToken cancellationToken, PlatformDbContext? context = null)
    {
        // A file not linked to a record (uploaded by an action or extension code without attaching it): only its
        // uploader or a super user may access it, not anyone who knows its id.
        if (row.TableName is null)
        {
            if (_permissions.IsSuper || user is { UserId: var id } && id != Guid.Empty && id == row.SystemCreatedBy) return;
            throw new PermissionDeniedException(permission == TablePermission.Read ? T("You do not have permission to read '{0}'.", row.FileName) : T("You do not have permission to change '{0}'.", row.FileName));
        }
        var model = context?.Metadata ?? await ReadAsync(c => Task.FromResult(c.Metadata), cancellationToken);
        // If the table is no longer installed, only a super user can access it.
        var table = model.Tables.FirstOrDefault(t => !t.IsExtension && t.QualifiedName == row.TableName);
        if (table is null ? !_permissions.IsSuper : !_permissions.Can(table.ClrType, permission))
            throw new PermissionDeniedException(permission == TablePermission.Read ? T("You do not have permission to read '{0}'.", row.FileName) : T("You do not have permission to change '{0}'.", row.FileName));
    }

    /// <summary>The name only (no folders), without control characters and at most 250 characters, keeping the extension.</summary>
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

/// <summary>A download: the file and either a signed link to redirect to or its content.</summary>
public sealed record FileDownload(StoredFileInfo File, Uri? Redirect, Stream? Content, bool Inline = false);

/// <summary>
/// Which files are shown in the browser without downloading: PDF and raster images. SVG, HTML and everything else are
/// always downloaded, so uploaded content never runs on our domain.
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

/// <summary>Content type from the file name extension, when the upload does not provide one.</summary>
public static class ContentTypes
{
    private static readonly Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider Provider = new();

    public static string For(string fileName) => Provider.TryGetContentType(fileName, out var type) ? type : "application/octet-stream";
}

/// <summary>
/// Deletes the attachments of rows being deleted, in the same save (<see cref="IRecordAttachments"/>). The cleanup removes
/// the objects later, once they have no row: if the save rolls back, they are still there.
/// </summary>
public sealed class StoredFileAttachments : IRecordAttachments
{
    public static readonly StoredFileAttachments Instance = new();

    public async Task OnDeletingAsync(PlatformDbContext context, IReadOnlyList<TableEntity> deleted, CancellationToken cancellationToken)
    {
        if (context.Metadata.FindTable(typeof(StoredFile)) is null) return;
        var ids = deleted.Where(e => e is not StoredFile).Select(e => e.SystemId).Distinct().ToList();
        if (ids.Count == 0) return;
        // No company filter: a record in a shared table can have attachments uploaded from several companies.
        var rows = await context.Set<StoredFile>().IgnoreQueryFilters()
            .Where(f => f.RecordId != null && ids.Contains(f.RecordId.Value))
            .ToListAsync(cancellationToken);
        context.RemoveRange(rows);
    }
}
