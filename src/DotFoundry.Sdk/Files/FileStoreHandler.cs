using System.Runtime.CompilerServices;

namespace DotFoundry.Files;

/// <summary>
/// A file storage provider: where an environment keeps the bytes of its files (attachments, <see cref="Tables.MediaAttribute"/>
/// fields, email attachments). The platform ships three (the environment's database, a server folder and S3); an extension
/// adds another one by deriving from <see cref="FileStoreHandler{TSettings}"/>:
/// <code>
/// [Caption("Example cloud storage")]
/// public sealed class ExampleCloudStore(IOutboundHttp http) : FileStoreHandler&lt;ExampleCloudSettings&gt;
/// {
///     public override async Task PutAsync(string key, Stream content, long length, string contentType, CancellationToken cancellationToken) { … }
///     public override Task&lt;Stream?&gt; OpenReadAsync(string key, CancellationToken cancellationToken) { … }
///     public override Task DeleteAsync(string key, CancellationToken cancellationToken) { … }
///     public override IAsyncEnumerable&lt;FileStoreItem&gt; ListAsync(string prefix, CancellationToken cancellationToken) { … }
/// }
///
/// public sealed class ExampleCloudSettings
/// {
///     [Required, Caption("Address")] public string Url { get; set; } = "https://files.example.com";
///     [Required, Secret, Caption("Access key")] public string AccessKey { get; set; } = "";
/// }
/// </code>
/// Installing the extension activates nothing: the platform detects the handler and lists it in the Admin center, where
/// platform staff fill in its settings and choose it for an environment; that change moves the existing files with a
/// migration task. The handler is created for each operation through injection (like a subscriber), with the same rules
/// as any extension code: outbound calls only through <see cref="Http.IOutboundHttp"/>, private addresses only if platform
/// staff allow them. Its identity is the full type name: renaming the class or its namespace leaves the files of
/// environments that use it unreachable. A handler whose settings type is not valid is <c>DF0515</c>.
/// <para>
/// Keys look like <c>env/{database}/files/{id}</c>, with <c>/</c> as separator, and are unique across environments, so one
/// bucket or folder can serve several. Store them as they come; <see cref="ListAsync"/> returns them the same way.
/// </para>
/// </summary>
public abstract class FileStoreHandler
{
    internal object? SettingsValue;

    /// <summary>
    /// Stores <paramref name="content"/> (exactly <paramref name="length"/> bytes) under <paramref name="key"/>, replacing
    /// it if it exists. Never leave a half-written object readable: write aside and swap, or rely on the service doing so.
    /// </summary>
    public abstract Task PutAsync(string key, Stream content, long length, string contentType, CancellationToken cancellationToken);

    /// <summary>
    /// The object's content, or null if it does not exist. The stream must stay readable after this method returns and is
    /// disposed by the caller.
    /// </summary>
    public abstract Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken);

    /// <summary>Deletes the object; deleting one that does not exist is not an error.</summary>
    public abstract Task DeleteAsync(string key, CancellationToken cancellationToken);

    /// <summary>Every object whose key starts with <paramref name="prefix"/>, in any order.</summary>
    public abstract IAsyncEnumerable<FileStoreItem> ListAsync(string prefix, CancellationToken cancellationToken);

    /// <summary>
    /// Checks that the settings work (the Admin center's "Test connection" and every switch to this provider). By default
    /// it lists one object; throw with a clear message if the service cannot be reached.
    /// </summary>
    public virtual async Task TestAsync(CancellationToken cancellationToken)
    {
        await foreach (var _ in ListAsync("env/", cancellationToken))
            break;
    }

    /// <summary>
    /// Copies an object inside the same store. By default it reads and writes the content through a temporary file; override
    /// it when the service copies on its own side.
    /// </summary>
    public virtual async Task CopyAsync(string sourceKey, string targetKey, CancellationToken cancellationToken)
    {
        await using var content = await OpenReadAsync(sourceKey, cancellationToken);
        if (content is null) return;
        var temporary = Path.GetTempFileName();
        try
        {
            await using var buffer = new FileStream(temporary, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous);
            await content.CopyToAsync(buffer, cancellationToken);
            buffer.Position = 0;
            await PutAsync(targetKey, buffer, buffer.Length, "application/octet-stream", cancellationToken);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>
    /// A temporary link the browser can download the object from directly, or null (the default) to send it through the
    /// application. With <paramref name="inline"/>, the browser should display it instead of downloading it.
    /// </summary>
    public virtual Task<Uri?> DownloadUriAsync(string key, string fileName, string contentType, bool inline, CancellationToken cancellationToken)
        => Task.FromResult<Uri?>(null);
}

/// <summary>
/// A file storage provider with settings: <typeparamref name="TSettings"/> is a class with a public parameterless
/// constructor whose public read/write properties (<c>string</c>, <c>bool</c>, <c>int</c>, <c>long</c> or <c>decimal</c>)
/// are what platform staff fill in, in the Admin center, for each environment. <c>[Caption]</c> names a setting,
/// <c>[Required]</c> makes it mandatory and <c>[Secret]</c> stores it encrypted and never shows it again. The values reach
/// the handler in <see cref="Settings"/>.
/// </summary>
public abstract class FileStoreHandler<TSettings> : FileStoreHandler where TSettings : class, new()
{
    /// <summary>The settings of the environment this handler is working for.</summary>
    public TSettings Settings => (TSettings)(SettingsValue ??= new TSettings());
}

/// <summary>An object of a store: its full key, size and last modification.</summary>
public sealed record FileStoreItem(string Key, long Size, DateTimeOffset LastModified);

/// <summary>Helpers for <see cref="FileStoreHandler.ListAsync"/> implementations.</summary>
public static class FileStoreItems
{
    /// <summary>Wraps an already known list as the asynchronous sequence <see cref="FileStoreHandler.ListAsync"/> returns.</summary>
    public static async IAsyncEnumerable<FileStoreItem> From(IEnumerable<FileStoreItem> items, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return item;
        }
    }
}
