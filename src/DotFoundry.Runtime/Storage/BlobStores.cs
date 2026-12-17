using System.Runtime.CompilerServices;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace DotFoundry.Runtime.Storage;

/// <summary>Where the platform stores file bytes (the <c>Storage</c> configuration section).</summary>
public enum StorageProvider
{
    /// <summary>
    /// Each environment's own PostgreSQL database (the default): no volume or service to set up, and copies, backups and
    /// restores of an environment always include its files.
    /// </summary>
    Database,
    /// <summary>A server folder (<see cref="StorageOptions.LocalPath"/>): development, tests or a single server with a volume.</summary>
    Local,
    /// <summary>An S3-compatible service (AWS S3, MinIO, Cloudflare R2, Backblaze B2, Wasabi...).</summary>
    S3,
}

/// <summary>
/// File storage configuration. In a deployment, the variables <c>Storage__Provider</c>, <c>Storage__S3__ServiceUrl</c>,
/// <c>Storage__S3__Bucket</c>, etc. (see <c>docs/deployment.md</c>).
/// </summary>
public sealed class StorageOptions
{
    public const string Section = "Storage";

    public StorageProvider Provider { get; set; } = StorageProvider.Database;

    /// <summary>
    /// Folder of the local provider; a relative path resolves from the process working directory. With the database
    /// provider, files found here at startup (left by the local provider) are moved into their environment's database.
    /// </summary>
    public string LocalPath { get; set; } = "App_Data/storage";

    /// <summary>Maximum size of an uploaded file, in bytes (2 GB by default).</summary>
    public long MaxFileSize { get; set; } = 2L * 1024 * 1024 * 1024;

    /// <summary>
    /// Hours the cleanup spares an unreferenced file or an object without a row before deleting it, so a file just
    /// uploaded to an unsaved field, or an upload in progress, is not lost.
    /// </summary>
    public int OrphanGraceHours { get; set; } = 24;

    public S3StorageOptions S3 { get; set; } = new();
}

public sealed class S3StorageOptions
{
    /// <summary>Service address (<c>https://s3.eu-west-1.amazonaws.com</c>, <c>http://minio:9000</c>...). Empty means AWS by region.</summary>
    public string? ServiceUrl { get; set; }
    public string Region { get; set; } = "us-east-1";
    public string? AccessKey { get; set; }
    public string? SecretKey { get; set; }
    public string Bucket { get; set; } = string.Empty;
    /// <summary>Use <c>service/bucket/key</c> addresses instead of <c>bucket.service/key</c>: required by MinIO and most compatible services.</summary>
    public bool ForcePathStyle { get; set; } = true;
    /// <summary>Common prefix for every key in the bucket (to share it with other applications); empty means none.</summary>
    public string Prefix { get; set; } = string.Empty;
    /// <summary>
    /// Download through a temporary signed link straight to the service (the browser bypasses the application). Without
    /// it, the application reads the object and sends it: required when the browser cannot reach the service (an internal network).
    /// </summary>
    public bool PresignedDownloads { get; set; } = true;
    public int DownloadLinkMinutes { get; set; } = 5;
}

/// <summary>A storage object: its full key, size and last modification.</summary>
public sealed record BlobInfo(string Key, long Size, DateTimeOffset LastModified);

/// <summary>The storage did not respond as expected (no connection, no permissions, missing bucket...).</summary>
public sealed class StorageException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The byte store, unaware of tables: keys use <c>/</c>, as in S3. Used by <see cref="FileStorage"/>
/// (a session's files), provisioning (copying or emptying an environment's prefix) and the cleanup.
/// </summary>
public interface IBlobStore
{
    Task PutAsync(string key, Stream content, long length, string contentType, CancellationToken cancellationToken = default);

    /// <summary>The object's content, or null if it does not exist.</summary>
    Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default);

    Task DeleteAsync(string key, CancellationToken cancellationToken = default);

    IAsyncEnumerable<BlobInfo> ListAsync(string prefix, CancellationToken cancellationToken = default);

    /// <summary>Copies every object from <paramref name="sourcePrefix"/> to <paramref name="targetPrefix"/> (on S3, within the service). Returns how many.</summary>
    Task<int> CopyPrefixAsync(string sourcePrefix, string targetPrefix, CancellationToken cancellationToken = default);

    /// <summary>Deletes every object under the prefix. Returns how many.</summary>
    Task<int> DeletePrefixAsync(string prefix, CancellationToken cancellationToken = default);

    /// <summary>
    /// A temporary direct download link, or null if the download must go through the application. With
    /// <paramref name="inline"/>, the browser displays it instead of downloading it (only requested for previewable files).
    /// </summary>
    Task<Uri?> DownloadUriAsync(string key, string fileName, string contentType, bool inline = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the objects of an environment live inside its database (<see cref="DatabaseBlobStore"/>): copying,
    /// renaming or dropping the database already copies, moves or deletes them, so the environment prefix is not handled separately.
    /// </summary>
    bool StoredWithEnvironmentDatabase => false;
}

/// <summary>Objects in a server folder: the key is the relative path.</summary>
public sealed class LocalDiskBlobStore : IBlobStore
{
    private readonly string _root;

    public LocalDiskBlobStore(string root)
    {
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
    }

    public string Root => _root;

    public async Task PutAsync(string key, Stream content, long length, string contentType, CancellationToken cancellationToken = default)
    {
        var path = PathOf(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Written aside and then moved, so nobody ever reads a partial file.
        var temporary = path + ".uploading";
        await using (var target = File.Create(temporary))
            await content.CopyToAsync(target, cancellationToken);
        File.Move(temporary, path, overwrite: true);
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default)
    {
        var path = PathOf(key);
        return Task.FromResult<Stream?>(File.Exists(path) ? File.OpenRead(path) : null);
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        File.Delete(PathOf(key));
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<BlobInfo> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        foreach (var file in Files(prefix))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = new FileInfo(file);
            yield return new BlobInfo(KeyOf(file), info.Length, info.LastWriteTimeUtc);
        }
    }

    public async Task<int> CopyPrefixAsync(string sourcePrefix, string targetPrefix, CancellationToken cancellationToken = default)
    {
        var count = 0;
        foreach (var file in Files(sourcePrefix))
        {
            var target = PathOf(targetPrefix + KeyOf(file)[sourcePrefix.Length..]);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using (var from = File.OpenRead(file))
            await using (var to = File.Create(target))
                await from.CopyToAsync(to, cancellationToken);
            count++;
        }
        return count;
    }

    public Task<int> DeletePrefixAsync(string prefix, CancellationToken cancellationToken = default)
    {
        var files = Files(prefix).ToList();
        foreach (var file in files) File.Delete(file);
        var folder = PathOf(prefix.TrimEnd('/'));
        if (prefix.EndsWith('/') && Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        return Task.FromResult(files.Count);
    }

    public Task<Uri?> DownloadUriAsync(string key, string fileName, string contentType, bool inline = false, CancellationToken cancellationToken = default)
        => Task.FromResult<Uri?>(null);

    private IEnumerable<string> Files(string prefix)
    {
        // The prefix may end at a folder ("env/x/") or mid-name: walk from its folder and filter.
        var slash = prefix.LastIndexOf('/');
        var folder = slash < 0 ? _root : PathOf(prefix[..slash]);
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".uploading", StringComparison.Ordinal) && KeyOf(f).StartsWith(prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
    }

    private string KeyOf(string path) => Path.GetRelativePath(_root, path).Replace(Path.DirectorySeparatorChar, '/');

    private string PathOf(string key)
    {
        if (key.Length == 0 || key.Split('/').Any(part => part is "" or "." or ".."))
            throw new StorageException($"'{key}' is not a valid storage key.");
        var path = Path.GetFullPath(Path.Combine(_root, key.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new StorageException($"'{key}' is not a valid storage key.");
        return path;
    }
}

/// <summary>Objects in a bucket of an S3-compatible service (AWSSDK.S3).</summary>
public sealed class S3BlobStore : IBlobStore, IDisposable
{
    private readonly AmazonS3Client _client;
    private readonly S3StorageOptions _options;

    public S3BlobStore(S3StorageOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Bucket))
            throw new InvalidOperationException("Storage:S3:Bucket is required when Storage:Provider is S3.");
        _options = options;
        var config = new AmazonS3Config
        {
            ForcePathStyle = options.ForcePathStyle,
            // Compatible services do not always understand the chunked checksums AWSSDK 4 sends by default.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };
        if (!string.IsNullOrWhiteSpace(options.ServiceUrl))
        {
            config.ServiceURL = options.ServiceUrl;
            config.AuthenticationRegion = options.Region;
        }
        else
            config.RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(options.Region);
        _client = options.AccessKey is { Length: > 0 }
            ? new AmazonS3Client(new BasicAWSCredentials(options.AccessKey, options.SecretKey), config)
            : new AmazonS3Client(config);
    }

    public Task PutAsync(string key, Stream content, long length, string contentType, CancellationToken cancellationToken = default)
        => Call(() => _client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _options.Bucket,
            Key = Full(key),
            InputStream = content,
            AutoCloseStream = false,
            ContentType = contentType,
            Headers = { ContentLength = length },
        }, cancellationToken));

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _client.GetObjectAsync(_options.Bucket, Full(key), cancellationToken);
            return response.ResponseStream;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (AmazonServiceException ex)
        {
            throw new StorageException($"Storage error reading '{key}': {ex.Message}", ex);
        }
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
        => Call(() => _client.DeleteObjectAsync(_options.Bucket, Full(key), cancellationToken));

    public async IAsyncEnumerable<BlobInfo> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var request = new ListObjectsV2Request { BucketName = _options.Bucket, Prefix = Full(prefix) };
        while (true)
        {
            var response = await Call(() => _client.ListObjectsV2Async(request, cancellationToken));
            foreach (var item in response.S3Objects ?? [])
                yield return new BlobInfo(item.Key[_options.Prefix.Length..], item.Size ?? 0, item.LastModified is { } at ? new DateTimeOffset(at.ToUniversalTime()) : DateTimeOffset.MinValue);
            if (response.IsTruncated != true) break;
            request.ContinuationToken = response.NextContinuationToken;
        }
    }

    public async Task<int> CopyPrefixAsync(string sourcePrefix, string targetPrefix, CancellationToken cancellationToken = default)
    {
        var count = 0;
        await foreach (var blob in ListAsync(sourcePrefix, cancellationToken))
        {
            // CopyObject: the service copies without the bytes passing through the application.
            var target = targetPrefix + blob.Key[sourcePrefix.Length..];
            await Call(() => _client.CopyObjectAsync(new CopyObjectRequest
            {
                SourceBucket = _options.Bucket, SourceKey = Full(blob.Key), DestinationBucket = _options.Bucket, DestinationKey = Full(target),
            }, cancellationToken));
            count++;
        }
        return count;
    }

    public async Task<int> DeletePrefixAsync(string prefix, CancellationToken cancellationToken = default)
    {
        var count = 0;
        var batch = new List<KeyVersion>();
        await foreach (var blob in ListAsync(prefix, cancellationToken))
        {
            batch.Add(new KeyVersion { Key = Full(blob.Key) });
            if (batch.Count == 1000) count += await DeleteBatchAsync(batch, cancellationToken);
        }
        if (batch.Count > 0) count += await DeleteBatchAsync(batch, cancellationToken);
        return count;
    }

    private async Task<int> DeleteBatchAsync(List<KeyVersion> keys, CancellationToken cancellationToken)
    {
        var request = new DeleteObjectsRequest { BucketName = _options.Bucket, Objects = [.. keys], Quiet = true };
        await Call(() => _client.DeleteObjectsAsync(request, cancellationToken));
        var count = keys.Count;
        keys.Clear();
        return count;
    }

    public Task<Uri?> DownloadUriAsync(string key, string fileName, string contentType, bool inline = false, CancellationToken cancellationToken = default)
        => Task.FromResult(DownloadUri(key, fileName, contentType, inline));

    private Uri? DownloadUri(string key, string fileName, string contentType, bool inline)
    {
        if (!_options.PresignedDownloads) return null;
        var request = new GetPreSignedUrlRequest
        {
            BucketName = _options.Bucket,
            Key = Full(key),
            Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.AddMinutes(_options.DownloadLinkMinutes),
            Protocol = _options.ServiceUrl?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true ? Protocol.HTTP : Protocol.HTTPS,
            ResponseHeaderOverrides =
            {
                ContentType = contentType,
                ContentDisposition = ContentDisposition(fileName, inline),
            },
        };
        return new Uri(_client.GetPreSignedURL(request));
    }

    /// <summary>Download (or inline view) header with the original name (non-ASCII characters included, RFC 6266).</summary>
    public static string ContentDisposition(string fileName, bool inline = false)
    {
        var ascii = new string(fileName.Select(c => c is >= ' ' and < (char)127 and not '"' and not '\\' ? c : '_').ToArray());
        return $"{(inline ? "inline" : "attachment")}; filename=\"{ascii}\"; filename*=UTF-8''{Uri.EscapeDataString(fileName)}";
    }

    private string Full(string key) => _options.Prefix + key;

    private static async Task<T> Call<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (AmazonServiceException ex)
        {
            throw new StorageException($"Storage error: {ex.Message}", ex);
        }
    }

    public void Dispose() => _client.Dispose();
}
