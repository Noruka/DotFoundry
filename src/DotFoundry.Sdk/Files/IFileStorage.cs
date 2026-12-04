using DotFoundry.Tables;

namespace DotFoundry.Files;

/// <summary>
/// The environment's files: record attachments and <see cref="MediaAttribute"/> field files. The bytes go to the
/// configured storage (local disk or an S3-compatible service) under the environment prefix, so copying an environment
/// copies its files and deleting it deletes them; each file's row (<c>dotfoundry.stored_file</c>) belongs to the session's
/// company. Get it through injection in a page action, a subscriber or a job; inside them, adding and deleting files is
/// part of their transaction.
/// </summary>
public interface IFileStorage
{
    /// <summary>
    /// Stores a standalone file to assign to a <see cref="MediaAttribute"/> field (<c>customer.Logo = file.Id</c>).
    /// <paramref name="table"/> and <paramref name="field"/> name the field it belongs to: downloading requires read access
    /// to that table and the cleanup deletes it when no row references it. Without them, any signed-in user can download it.
    /// </summary>
    Task<StoredFileInfo> SaveAsync(string fileName, string? contentType, Stream content, Type? table = null, string? field = null, CancellationToken cancellationToken = default);

    /// <summary>Attaches a file to a record. Deleting the record deletes its attachments.</summary>
    Task<StoredFileInfo> AttachAsync(TableEntity record, string fileName, string? contentType, Stream content, CancellationToken cancellationToken = default);

    /// <summary>A record's attachments, oldest first.</summary>
    Task<IReadOnlyList<StoredFileInfo>> AttachmentsAsync(TableEntity record, CancellationToken cancellationToken = default);

    /// <summary>A file of the session's company, or null if it does not exist.</summary>
    Task<StoredFileInfo?> FindAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Opens a file's content for reading; <see cref="PlatformException"/> if it does not exist.</summary>
    Task<Stream> OpenReadAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Deletes a file (an attachment or a field's file). Does nothing if it does not exist.</summary>
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>The file's download address in the application (<c>/files/{id}</c>): checks the session and permissions.</summary>
    string DownloadUrl(Guid id);
}

/// <summary>What is known about a stored file: name, type, size, SHA-256 hash, and who uploaded it and when.</summary>
public sealed record StoredFileInfo(Guid Id, string FileName, string ContentType, long Size, string Sha256, DateTimeOffset CreatedAt, Guid CreatedBy)
{
    /// <summary>Whether it is an image (by content type): the UI previews it.</summary>
    public bool IsImage => ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
}
