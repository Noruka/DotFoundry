using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>The file stores the platform itself provides; extensions add more (<c>FileStoreHandler</c>).</summary>
public enum PlatformFileStore
{
    /// <summary>Each environment's own database: nothing to set up, and copies and backups include the files.</summary>
    Database,
    /// <summary>A folder on the server: development, tests or a single server with a volume.</summary>
    Local,
    /// <summary>An S3-compatible service (AWS S3, MinIO, Cloudflare R2, Backblaze B2, Wasabi...).</summary>
    S3,
}

/// <summary>
/// The platform's file storage settings, set by platform staff in the Admin center: the store of every environment that
/// does not choose its own, the local folder and S3 settings, and the upload and cleanup limits.
/// </summary>
[Table("file_storage_settings", DataPerCompany = false), Caption("File Storage")]
public class FileStorageSettings : SetupTable
{
    [Field("store"), Caption("Store")]
    public PlatformFileStore Store { get; set; }

    /// <summary>
    /// The store that holds files saved before each file recorded its store (the one in use when this row was created). Never
    /// changes: those files keep pointing there until a migration moves them.
    /// </summary>
    [MaxLength(250), Field("legacy_store"), Caption("Store of older files")]
    public string LegacyStore { get; set; } = string.Empty;

    [MaxLength(500), Field("local_path"), Caption("Local folder")]
    public string LocalPath { get; set; } = "App_Data/storage";

    [MaxLength(500), Field("s3_service_url"), Caption("S3 address")]
    public string? S3ServiceUrl { get; set; }

    [MaxLength(50), Field("s3_region"), Caption("S3 region")]
    public string S3Region { get; set; } = "us-east-1";

    [MaxLength(200), Field("s3_access_key"), Caption("S3 access key")]
    public string? S3AccessKey { get; set; }

    /// <summary>The S3 secret key, encrypted with Data Protection; never returned to the UI.</summary>
    [Field("s3_protected_secret_key"), Caption("S3 secret key")]
    public string? S3ProtectedSecretKey { get; set; }

    [MaxLength(200), Field("s3_bucket"), Caption("S3 bucket")]
    public string? S3Bucket { get; set; }

    [Field("s3_force_path_style"), Caption("S3 path-style addresses")]
    public bool S3ForcePathStyle { get; set; } = true;

    [MaxLength(200), Field("s3_prefix"), Caption("S3 key prefix")]
    public string? S3Prefix { get; set; }

    [Field("s3_presigned_downloads"), Caption("S3 direct downloads")]
    public bool S3PresignedDownloads { get; set; } = true;

    [Field("s3_download_link_minutes"), Caption("S3 download link minutes")]
    public int S3DownloadLinkMinutes { get; set; } = 5;

    [Field("max_file_size_mb"), Caption("Maximum file size (MB)")]
    public long MaxFileSizeMb { get; set; } = 2048;

    [Field("orphan_grace_hours"), Caption("Cleanup grace (hours)")]
    public int OrphanGraceHours { get; set; } = 24;
}

/// <summary>
/// A file store an environment can use: one an installed extension declares, detected when the environment loads its
/// extensions, with the settings platform staff filled in for that environment. Secret settings are encrypted with Data
/// Protection inside <see cref="Settings"/>.
/// </summary>
[Table("environment_file_store", DataPerCompany = false), Caption("Environment File Store")]
public class EnvironmentFileStore : TableEntity
{
    [Key, Field("id"), Caption("ID")]
    public Guid Id { get; set; }

    [MaxLength(40), Field("environment"), Caption("Environment")]
    public string Environment { get; set; } = string.Empty;

    /// <summary>The handler's full type name.</summary>
    [MaxLength(250), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(250), Field("caption"), Caption("Name")]
    public string Caption { get; set; } = string.Empty;

    [MaxLength(130), Field("extension"), Caption("Extension")]
    public string ExtensionId { get; set; } = string.Empty;

    /// <summary>The settings the handler declares (name, caption, type, secret, required), as JSON.</summary>
    [Field("schema"), Caption("Settings definition")]
    public string Schema { get; set; } = "[]";

    /// <summary>The values staff entered, as a JSON object; secret values are protected.</summary>
    [Field("settings"), Caption("Settings")]
    public string Settings { get; set; } = "{}";

    /// <summary>Whether the extension that declares it is still installed in the environment.</summary>
    [Field("available"), Caption("Available")]
    public bool Available { get; set; } = true;

    [Field("detected_at"), Caption("Detected")]
    public DateTimeOffset DetectedAt { get; set; }
}

/// <summary>State of a file migration.</summary>
public enum FileMigrationStatus
{
    [Style(FieldStyle.Ambiguous)] Pending,
    [Style(FieldStyle.Ambiguous)] Running,
    [Style(FieldStyle.Favorable)] Completed,
    [Style(FieldStyle.Subordinate)] Cancelled,
    [Style(FieldStyle.Unfavorable)] Failed,
}

/// <summary>
/// Moving an environment's files to another store, created when its store changes. Whichever process runs the environment
/// works through it; each file records its own store, so the work resumes where it stopped after a restart. While it is
/// pending or running, the environment's store cannot change again.
/// </summary>
[Table("file_migration", DataPerCompany = false), Caption("File Migration")]
public class FileMigration : TableEntity
{
    [Key, Field("id"), Caption("ID")]
    public Guid Id { get; set; }

    [MaxLength(40), Field("environment"), Caption("Environment")]
    public string Environment { get; set; } = string.Empty;

    /// <summary>The store the files move to: <c>database</c>, <c>local</c>, <c>s3</c> or a handler's full type name.</summary>
    [MaxLength(250), Field("target"), Caption("Target")]
    public string Target { get; set; } = string.Empty;

    [Field("status"), Caption("Status")]
    public FileMigrationStatus Status { get; set; }

    [Field("total"), Caption("Files")]
    public int Total { get; set; }

    [Field("moved"), Caption("Moved")]
    public int Moved { get; set; }

    [Field("failed"), Caption("Failed")]
    public int Failed { get; set; }

    [Field("bytes"), Caption("Bytes moved")]
    public long Bytes { get; set; }

    [MaxLength(2000), Field("last_error"), Caption("Last error")]
    public string? LastError { get; set; }

    [Field("started_at"), Caption("Started")]
    public DateTimeOffset? StartedAt { get; set; }

    [Field("finished_at"), Caption("Finished")]
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>The process working on it, so two replicas never move the same files at once.</summary>
    [MaxLength(100), Field("lease_owner"), Caption("Worker")]
    public string? LeaseOwner { get; set; }

    [Field("lease_until"), Caption("Lease until")]
    public DateTimeOffset? LeaseUntil { get; set; }

    public bool IsOpen => Status is FileMigrationStatus.Pending or FileMigrationStatus.Running;
}

/// <summary>
/// An internal network address extensions may call (their outbound HTTP, file store handlers included): an IP address, a
/// CIDR range or a host name (<c>*.example.com</c> for its subdomains). Without an environment it applies to all of them.
/// </summary>
[Table("private_network_rule", DataPerCompany = false), Caption("Allowed Private Address")]
public class PrivateNetworkRule : TableEntity
{
    [Key, Field("id"), Caption("ID")]
    public Guid Id { get; set; }

    /// <summary>The environment it applies to; empty means every environment.</summary>
    [MaxLength(40), Field("environment"), Caption("Environment")]
    public string? Environment { get; set; }

    [MaxLength(255), Field("entry"), Caption("Address")]
    public string Entry { get; set; } = string.Empty;

    [MaxLength(250), Field("description"), Caption("Description")]
    public string? Description { get; set; }
}
