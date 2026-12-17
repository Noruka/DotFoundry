using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.Storage;

/// <summary>The file storage settings in effect (the Admin center's "Files" page).</summary>
public sealed record EffectiveFileStorage(string Store, string LegacyStore, string LocalPath, S3StorageOptions S3, long MaxFileSize, int OrphanGraceHours);

/// <summary>
/// The platform's file storage settings (<see cref="FileStorageSettings"/> in the control plane) and the built-in stores
/// they describe. Cached and read again every minute, so other replicas pick up a change; a save refreshes at once here.
/// The deprecated <c>Storage</c> configuration section only seeds the row the first time. Singleton.
/// </summary>
public sealed class FileStorageSettingsService(EnvironmentRegistry registry, IServiceScopeFactory scopes, StorageOptions configured, ILogger<FileStorageSettingsService> logger,
    IDataProtectionProvider? protection = null, IBlobStore? overrideStore = null)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

    private readonly IDataProtector? _protector = protection?.CreateProtector("DotFoundry.FileStorage.v1");
    private readonly object _gate = new();
    private (EffectiveFileStorage Settings, DateTime ReadAt)? _snapshot;
    private (string Fingerprint, IBlobStore Store)? _local, _s3;
    private DatabaseBlobStore? _database;

    /// <summary>The settings in effect; before the control plane answers, the configuration's.</summary>
    public EffectiveFileStorage Current
    {
        get
        {
            var snapshot = _snapshot;
            if (snapshot is { } s && DateTime.UtcNow - s.ReadAt < Lifetime) return s.Settings;
            EffectiveFileStorage settings;
            try
            {
                settings = Effective(LoadAsync(CancellationToken.None).GetAwaiter().GetResult());
            }
            catch (Exception ex) when (ex is Npgsql.NpgsqlException or InvalidOperationException)
            {
                logger.LogWarning(ex, "The file storage settings could not be read; using the previous ones.");
                settings = snapshot?.Settings ?? Effective(null);
            }
            _snapshot = (settings, DateTime.UtcNow);
            return settings;
        }
    }

    /// <summary>The row as saved (a new one with the configuration's values if it was never saved).</summary>
    public async Task<FileStorageSettings> ReadAsync(CancellationToken cancellationToken = default)
        => await LoadAsync(cancellationToken) ?? FromConfiguration();

    /// <summary>Whether the S3 secret key is set (it is never shown).</summary>
    public bool HasS3SecretKey(FileStorageSettings row) => !string.IsNullOrEmpty(row.S3ProtectedSecretKey);

    /// <summary>
    /// Saves the settings. <paramref name="s3SecretKey"/>: null keeps the stored one, empty clears it. Does not check
    /// whether the store changed: <see cref="FileMigrations.ChangePlatformSettingsAsync"/> does that before calling this.
    /// </summary>
    public async Task<FileStorageSettings> SaveAsync(FileStorageSettings values, string? s3SecretKey, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var context = registry.ControlPlane.CreateContext(scope.ServiceProvider.GetRequiredService<EntityHooksInterceptor>());
        FileStorageSettings? saved = null;
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            var row = await db.Set<FileStorageSettings>().FirstOrDefaultAsync(cancellationToken);
            if (row is null)
            {
                row = FromConfiguration();
                db.Add(row);
            }
            row.Store = values.Store;
            row.LocalPath = string.IsNullOrWhiteSpace(values.LocalPath) ? "App_Data/storage" : values.LocalPath.Trim();
            row.S3ServiceUrl = Blank(values.S3ServiceUrl);
            row.S3Region = string.IsNullOrWhiteSpace(values.S3Region) ? "us-east-1" : values.S3Region.Trim();
            row.S3AccessKey = Blank(values.S3AccessKey);
            if (s3SecretKey is not null)
                row.S3ProtectedSecretKey = s3SecretKey.Length == 0 ? null : Protect(s3SecretKey);
            row.S3Bucket = Blank(values.S3Bucket);
            row.S3ForcePathStyle = values.S3ForcePathStyle;
            row.S3Prefix = Blank(values.S3Prefix);
            row.S3PresignedDownloads = values.S3PresignedDownloads;
            row.S3DownloadLinkMinutes = Math.Clamp(values.S3DownloadLinkMinutes, 1, 7 * 24 * 60);
            row.MaxFileSizeMb = Math.Max(1, values.MaxFileSizeMb);
            row.OrphanGraceHours = Math.Max(1, values.OrphanGraceHours);
            saved = row;
        }, cancellationToken);
        _snapshot = null;
        return saved!;
    }

    /// <summary>
    /// At startup of the main instance: creates the row from the deprecated <c>Storage</c> section if it does not exist yet,
    /// so an installation keeps its store, folder and S3 bucket without a manual step.
    /// </summary>
    public async Task EnsureAsync(bool sectionConfigured, CancellationToken cancellationToken = default)
    {
        if (await LoadAsync(cancellationToken) is not null) return;
        await using var scope = scopes.CreateAsyncScope();
        await using var context = registry.ControlPlane.CreateContext(scope.ServiceProvider.GetRequiredService<EntityHooksInterceptor>());
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            if (await db.Set<FileStorageSettings>().AnyAsync(cancellationToken)) return;
            db.Add(FromConfiguration());
        }, cancellationToken);
        if (sectionConfigured)
            logger.LogWarning("The Storage configuration section is deprecated: its values were copied to the Admin center (Files) and are ignored from now on. Remove the Storage__* variables.");
        _snapshot = null;
    }

    /// <summary>The built-in store with that code (<c>database</c>, <c>local</c>, <c>s3</c>), or null for another code.</summary>
    public IBlobStore? BuiltIn(string code)
    {
        if (overrideStore is not null && FileStoreCodes.IsBuiltIn(code)) return overrideStore;
        var settings = Current;
        lock (_gate)
        {
            switch (code)
            {
                case FileStoreCodes.Database:
                    return _database ??= new DatabaseBlobStore(registry.StorageConnectionStringFor);
                case FileStoreCodes.Local:
                    var path = settings.LocalPath;
                    if (_local is not { } local || local.Fingerprint != path)
                        _local = (path, new LocalDiskBlobStore(path));
                    return _local.Value.Store;
                case FileStoreCodes.S3:
                    var s3 = settings.S3;
                    var fingerprint = string.Join('|', s3.ServiceUrl, s3.Region, s3.AccessKey, s3.SecretKey, s3.Bucket, s3.ForcePathStyle, s3.Prefix, s3.PresignedDownloads, s3.DownloadLinkMinutes);
                    if (_s3 is not { } current || current.Fingerprint != fingerprint)
                    {
                        if (string.IsNullOrWhiteSpace(s3.Bucket))
                            throw new StorageException($"The S3 store has no bucket: set it in the Admin center (Files). ({FileStoreErrors.InvalidSettings})");
                        (_s3?.Store as IDisposable)?.Dispose();
                        _s3 = (fingerprint, new S3BlobStore(s3));
                    }
                    return _s3.Value.Store;
                default:
                    return null;
            }
        }
    }

    /// <summary>Whether a built-in store can be chosen with the current settings (S3 needs a bucket).</summary>
    public bool IsConfigured(string code) => code switch
    {
        FileStoreCodes.Database or FileStoreCodes.Local => true,
        FileStoreCodes.S3 => overrideStore is not null || !string.IsNullOrWhiteSpace(Current.S3.Bucket),
        _ => false,
    };

    private async Task<FileStorageSettings?> LoadAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var context = registry.ControlPlane.CreateContext(scope.ServiceProvider.GetRequiredService<EntityHooksInterceptor>());
        return await context.Set<FileStorageSettings>().AsNoTracking().FirstOrDefaultAsync(cancellationToken);
    }

    private EffectiveFileStorage Effective(FileStorageSettings? row)
    {
        row ??= FromConfiguration();
        var store = FileStoreCodes.Of(row.Store);
        return new EffectiveFileStorage(store, string.IsNullOrEmpty(row.LegacyStore) ? store : row.LegacyStore, row.LocalPath,
            new S3StorageOptions
            {
                ServiceUrl = row.S3ServiceUrl, Region = row.S3Region, AccessKey = row.S3AccessKey, SecretKey = Unprotect(row.S3ProtectedSecretKey),
                Bucket = row.S3Bucket ?? string.Empty, ForcePathStyle = row.S3ForcePathStyle, Prefix = row.S3Prefix ?? string.Empty,
                PresignedDownloads = row.S3PresignedDownloads, DownloadLinkMinutes = row.S3DownloadLinkMinutes,
            },
            row.MaxFileSizeMb * 1024 * 1024, row.OrphanGraceHours);
    }

    private FileStorageSettings FromConfiguration()
    {
        var store = configured.Provider switch
        {
            StorageProvider.Local => PlatformFileStore.Local,
            StorageProvider.S3 => PlatformFileStore.S3,
            _ => PlatformFileStore.Database,
        };
        return new FileStorageSettings
        {
            Store = store, LegacyStore = FileStoreCodes.Of(store), LocalPath = configured.LocalPath,
            S3ServiceUrl = Blank(configured.S3.ServiceUrl), S3Region = configured.S3.Region, S3AccessKey = Blank(configured.S3.AccessKey),
            S3ProtectedSecretKey = string.IsNullOrEmpty(configured.S3.SecretKey) ? null : Protect(configured.S3.SecretKey),
            S3Bucket = Blank(configured.S3.Bucket), S3ForcePathStyle = configured.S3.ForcePathStyle, S3Prefix = Blank(configured.S3.Prefix),
            S3PresignedDownloads = configured.S3.PresignedDownloads, S3DownloadLinkMinutes = configured.S3.DownloadLinkMinutes,
            MaxFileSizeMb = Math.Max(1, configured.MaxFileSize / (1024 * 1024)), OrphanGraceHours = configured.OrphanGraceHours,
        };
    }

    private string Protect(string value) => _protector?.Protect(value) ?? value;

    private string? Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value) || _protector is null) return value;
        try
        {
            return _protector.Unprotect(value);
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            logger.LogError(ex, "The S3 secret key cannot be decrypted (the Data Protection keys changed); enter it again in the Admin center.");
            return null;
        }
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>The codes of the built-in stores; any other code is the full type name of an extension's handler.</summary>
public static class FileStoreCodes
{
    public const string Database = "database";
    public const string Local = "local";
    public const string S3 = "s3";

    public static bool IsBuiltIn(string code) => code is Database or Local or S3;

    public static string Of(PlatformFileStore store) => store switch
    {
        PlatformFileStore.Local => Local,
        PlatformFileStore.S3 => S3,
        _ => Database,
    };
}
