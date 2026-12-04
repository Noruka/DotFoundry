using System.Runtime.CompilerServices;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace DotFoundry.Runtime.Storage;

/// <summary>Dónde guarda la plataforma los bytes de los archivos (sección <c>Storage</c> de la configuración).</summary>
public enum StorageProvider
{
    /// <summary>Una carpeta del servidor (<see cref="StorageOptions.LocalPath"/>): desarrollo, pruebas o un solo servidor con volumen.</summary>
    Local,
    /// <summary>Un servicio compatible con S3 (AWS S3, MinIO, Cloudflare R2, Backblaze B2, Wasabi...).</summary>
    S3,
}

/// <summary>
/// Configuración del almacenamiento de archivos (15/10/2026). En un despliegue, variables <c>Storage__Provider</c>,
/// <c>Storage__S3__ServiceUrl</c>, <c>Storage__S3__Bucket</c>, etc. (ver <c>docs/despliegue.md</c>).
/// </summary>
public sealed class StorageOptions
{
    public const string Section = "Storage";

    public StorageProvider Provider { get; set; } = StorageProvider.Local;

    /// <summary>Carpeta del proveedor local; relativa, se resuelve desde la carpeta de trabajo del proceso.</summary>
    public string LocalPath { get; set; } = "App_Data/storage";

    /// <summary>Tamaño máximo de un archivo subido, en bytes (50 MB por defecto).</summary>
    public long MaxFileSize { get; set; } = 50L * 1024 * 1024;

    /// <summary>
    /// Horas que la limpieza respeta un archivo sin referenciar o un objeto sin fila antes de borrarlo: un archivo recién
    /// subido a un campo aún no guardado, o una subida a medias, no se pierden.
    /// </summary>
    public int OrphanGraceHours { get; set; } = 24;

    public S3StorageOptions S3 { get; set; } = new();
}

public sealed class S3StorageOptions
{
    /// <summary>Dirección del servicio (<c>https://s3.eu-west-1.amazonaws.com</c>, <c>http://minio:9000</c>...). Vacía, AWS por la región.</summary>
    public string? ServiceUrl { get; set; }
    public string Region { get; set; } = "us-east-1";
    public string? AccessKey { get; set; }
    public string? SecretKey { get; set; }
    public string Bucket { get; set; } = string.Empty;
    /// <summary>Direcciones <c>servicio/bucket/clave</c> en vez de <c>bucket.servicio/clave</c>: lo que piden MinIO y la mayoría de compatibles.</summary>
    public bool ForcePathStyle { get; set; } = true;
    /// <summary>Prefijo común de todas las claves en el bucket (para compartirlo con otras aplicaciones); vacío, ninguno.</summary>
    public string Prefix { get; set; } = string.Empty;
    /// <summary>
    /// Descargar con un enlace firmado y temporal directo al servicio (el navegador no pasa por la aplicación). Sin él, la
    /// aplicación lee el objeto y lo envía: hace falta si el servicio no es accesible desde el navegador (una red interna).
    /// </summary>
    public bool PresignedDownloads { get; set; } = true;
    public int DownloadLinkMinutes { get; set; } = 5;
}

/// <summary>Un objeto del almacenamiento: su clave completa, tamaño y última modificación.</summary>
public sealed record BlobInfo(string Key, long Size, DateTimeOffset LastModified);

/// <summary>El almacenamiento no respondió como se esperaba (sin conexión, sin permisos, bucket inexistente...).</summary>
public sealed class StorageException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// El almacén de bytes, sin saber nada de entornos ni de tablas: claves con <c>/</c>, como en S3. Lo usan
/// <see cref="FileStorage"/> (los archivos de una sesión), el aprovisionamiento (copiar o vaciar el prefijo de un entorno)
/// y la limpieza.
/// </summary>
public interface IBlobStore
{
    Task PutAsync(string key, Stream content, long length, string contentType, CancellationToken cancellationToken = default);

    /// <summary>El contenido del objeto, o null si no existe.</summary>
    Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default);

    Task DeleteAsync(string key, CancellationToken cancellationToken = default);

    IAsyncEnumerable<BlobInfo> ListAsync(string prefix, CancellationToken cancellationToken = default);

    /// <summary>Copia cada objeto de <paramref name="sourcePrefix"/> a <paramref name="targetPrefix"/> (en S3, en el propio servicio). Devuelve cuántos.</summary>
    Task<int> CopyPrefixAsync(string sourcePrefix, string targetPrefix, CancellationToken cancellationToken = default);

    /// <summary>Borra todos los objetos del prefijo. Devuelve cuántos.</summary>
    Task<int> DeletePrefixAsync(string prefix, CancellationToken cancellationToken = default);

    /// <summary>
    /// Un enlace temporal de descarga directa, o null si la descarga tiene que pasar por la aplicación. Con
    /// <paramref name="inline"/>, el navegador lo muestra en lugar de descargarlo (solo se pide para lo que se puede previsualizar).
    /// </summary>
    Uri? DownloadUri(string key, string fileName, string contentType, bool inline = false);
}

/// <summary>Los objetos en una carpeta del servidor: la clave es la ruta relativa.</summary>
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
        // Se escribe aparte y se mueve: nadie lee nunca un archivo a medias.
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

    public Uri? DownloadUri(string key, string fileName, string contentType, bool inline = false) => null;

    private IEnumerable<string> Files(string prefix)
    {
        // El prefijo puede acabar en carpeta («env/x/») o a mitad de nombre: se recorre desde su carpeta y se filtra.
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

/// <summary>Los objetos en un bucket de un servicio compatible con S3 (AWSSDK.S3).</summary>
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
            // Los servicios compatibles no siempre entienden las sumas de verificación por trozos que AWSSDK 4 manda por defecto.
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
            // CopyObject: el servicio copia sin que los bytes pasen por la aplicación.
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

    public Uri? DownloadUri(string key, string fileName, string contentType, bool inline = false)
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

    /// <summary>Cabecera de descarga (o de vista en línea) con el nombre original (también con caracteres no ASCII, RFC 6266).</summary>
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
