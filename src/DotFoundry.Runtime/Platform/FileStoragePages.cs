using System.ComponentModel.DataAnnotations;
using DotFoundry.ControlPlane;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Http;
using DotFoundry.Runtime.Storage;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Platform;

/// <summary>
/// The platform's file storage settings in the Admin center: a virtual table over the control plane's
/// <see cref="FileStorageSettings"/> (<see cref="PlatformFileSettingsSource"/>).
/// </summary>
[Table("platform_file_settings", Type = TableType.Virtual), Caption("File storage")]
public class PlatformFileSettings : SetupTable
{
    [Field("store"), Caption("Store")]
    public PlatformFileStore Store { get; set; }

    [Field("max_file_size_mb"), Caption("Maximum file size (MB)")]
    public long MaxFileSizeMb { get; set; } = 2048;

    [Field("orphan_grace_hours"), Caption("Orphan grace period (hours)")]
    public int OrphanGraceHours { get; set; } = 24;

    [MaxLength(500), Field("local_path"), Caption("Folder")]
    public string LocalPath { get; set; } = "App_Data/storage";

    [MaxLength(500), Field("s3_service_url"), Caption("Service address")]
    public string? S3ServiceUrl { get; set; }

    [MaxLength(60), Field("s3_region"), Caption("Region")]
    public string S3Region { get; set; } = "us-east-1";

    [MaxLength(250), Field("s3_bucket"), Caption("Bucket")]
    public string? S3Bucket { get; set; }

    [MaxLength(250), Field("s3_prefix"), Caption("Key prefix")]
    public string? S3Prefix { get; set; }

    [MaxLength(250), Field("s3_access_key"), Caption("Access key")]
    public string? S3AccessKey { get; set; }

    /// <summary>Write-only: a new secret key. It is stored encrypted.</summary>
    [MaxLength(500), Field("s3_secret_key"), Caption("Secret key")]
    public string? S3SecretKey { get; set; }

    [Field("has_s3_secret_key"), Caption("Has secret key")]
    public bool HasS3SecretKey { get; set; }

    [Field("s3_force_path_style"), Caption("Path-style addresses")]
    public bool S3ForcePathStyle { get; set; } = true;

    [Field("s3_presigned_downloads"), Caption("Direct downloads")]
    public bool S3PresignedDownloads { get; set; } = true;

    [Field("s3_download_link_minutes"), Caption("Download link minutes")]
    public int S3DownloadLinkMinutes { get; set; } = 5;

    [Field("open_migrations"), Caption("Migrations in progress")]
    public int OpenMigrations { get; set; }
}

/// <summary>
/// "File storage": where every environment that does not choose its own store keeps its files, and the upload limits.
/// Changing the store moves the files of those environments in the background.
/// </summary>
[Page(UsageCategory.Administration), Caption("File storage"), AdminCenterPage]
public class PlatformFileSettingsCard : SetupPage<PlatformFileSettings>
{
    protected override void Build(CardBuilder<PlatformFileSettings> card)
    {
        card.Group("General", g =>
        {
            g.Description("The store of every environment that does not choose its own on its card. Changing it moves their files there in the background, and it cannot change again until that finishes or is cancelled.");
            g.Field(f => f.Store).Help("Database: each environment's own database, nothing to set up. Folder: a folder on the server. S3: an S3-compatible service.");
            g.Field(f => f.OpenMigrations).ReadOnly().Help("Environments whose files are still being moved. Follow them on each environment's card.");
            g.Field(f => f.MaxFileSizeMb).Help("The largest file a user can upload, in every environment.");
            g.Field(f => f.OrphanGraceHours).Help("How long a stored object without its file record is kept before the nightly cleanup deletes it.");
        });
        card.Group("Folder", g =>
        {
            g.Visible(f => f.Store == PlatformFileStore.Local);
            g.Field(f => f.LocalPath).FullWidth().Help("Relative to the application folder or absolute. In a container, a mounted volume.");
        });
        card.Group("S3", g =>
        {
            g.Visible(f => f.Store == PlatformFileStore.S3);
            g.Field(f => f.S3ServiceUrl).Control(FieldControl.Url).Help("Empty for AWS S3. For another service, its address (https://s3.example.com).");
            g.Field(f => f.S3Region);
            g.Field(f => f.S3Bucket);
            g.Field(f => f.S3Prefix).Help("Optional: a folder inside the bucket for this platform.");
            g.Field(f => f.S3AccessKey);
            g.Field(f => f.S3SecretKey).Control(FieldControl.Password).Help("Write a new secret key to set it. It is stored encrypted and never shown.");
            g.Field(f => f.HasS3SecretKey).ReadOnly();
            g.Field(f => f.S3ForcePathStyle).Help("Bucket in the path instead of the host name: MinIO and most self-hosted services need it.");
            g.Field(f => f.S3PresignedDownloads).Help("Browsers download files straight from the service with a short-lived link, instead of through the server.");
            g.Field(f => f.S3DownloadLinkMinutes);
        });
    }

    [PageAction("Test connection", Icon = Icon.PlugZap, Promoted = true, Tooltip = "Lists the store with the saved settings and tells whether it answered.")]
    public async Task Test(PlatformFileSettings settings, ActionContext<PlatformFileSettings> context, FileStores stores, IAdminCenterAccess access, CancellationToken cancellationToken)
    {
        access.Scope(context.User).RequireStaff();
        await stores.TestAsync(string.Empty, FileStoreCodes.Of(settings.Store), cancellationToken);
        context.Message(T("The store answers with these settings."));
    }

    [PageAction("File stores", Icon = Icon.Database, Area = ActionArea.Related, Tooltip = "The stores that the extensions of each environment add.")]
    public void Stores(ActionContext<PlatformFileSettings> context) => context.Hyperlink("/" + AdminCenter.PathSegment + "/file-stores");

    [PageAction("Private network", Icon = Icon.Network, Area = ActionArea.Related, Tooltip = "The internal addresses extensions may call, such as a storage server on your network.")]
    public void PrivateNetwork(ActionContext<PlatformFileSettings> context) => context.Hyperlink("/" + AdminCenter.PathSegment + "/private-network");
}

/// <summary>The file storage settings: only platform staff see and change them.</summary>
public sealed class PlatformFileSettingsSource(FileMigrations migrations, FileStorageSettingsService settings, IAdminCenterAccess access, ICurrentUser user)
    : TableSource<PlatformFileSettings>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Modify;

    public override bool CanAccess(ICurrentUser user) => access.Scope(user).IsStaff;

    public override async Task<IReadOnlyList<PlatformFileSettings>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => [await RowAsync(await settings.ReadAsync(cancellationToken), cancellationToken)];

    public override async Task<PlatformFileSettings> ModifyAsync(PlatformFileSettings row, CancellationToken cancellationToken)
    {
        access.Scope(user).RequireStaff();
        if (row.MaxFileSizeMb < 1)
            throw new FieldValidationException(nameof(PlatformFileSettings.MaxFileSizeMb), T("The maximum file size must be at least 1 MB."));
        if (row.OrphanGraceHours < 1)
            throw new FieldValidationException(nameof(PlatformFileSettings.OrphanGraceHours), T("The grace period must be at least 1 hour."));
        var saved = await PlatformErrors.RunAsync(() => migrations.ChangePlatformSettingsAsync(new FileStorageSettings
        {
            Store = row.Store, LocalPath = string.IsNullOrWhiteSpace(row.LocalPath) ? "App_Data/storage" : row.LocalPath.Trim(),
            S3ServiceUrl = Blank(row.S3ServiceUrl), S3Region = string.IsNullOrWhiteSpace(row.S3Region) ? "us-east-1" : row.S3Region.Trim(),
            S3AccessKey = Blank(row.S3AccessKey), S3Bucket = Blank(row.S3Bucket), S3ForcePathStyle = row.S3ForcePathStyle, S3Prefix = Blank(row.S3Prefix),
            S3PresignedDownloads = row.S3PresignedDownloads, S3DownloadLinkMinutes = Math.Clamp(row.S3DownloadLinkMinutes, 1, 10080),
            MaxFileSizeMb = row.MaxFileSizeMb, OrphanGraceHours = row.OrphanGraceHours,
        }, string.IsNullOrEmpty(row.S3SecretKey) ? null : row.S3SecretKey, cancellationToken));
        return await RowAsync(saved, cancellationToken);
    }

    private async Task<PlatformFileSettings> RowAsync(FileStorageSettings row, CancellationToken cancellationToken) => new()
    {
        Store = row.Store, MaxFileSizeMb = row.MaxFileSizeMb, OrphanGraceHours = row.OrphanGraceHours, LocalPath = row.LocalPath,
        S3ServiceUrl = row.S3ServiceUrl, S3Region = row.S3Region, S3Bucket = row.S3Bucket, S3Prefix = row.S3Prefix, S3AccessKey = row.S3AccessKey,
        HasS3SecretKey = settings.HasS3SecretKey(row), S3ForcePathStyle = row.S3ForcePathStyle, S3PresignedDownloads = row.S3PresignedDownloads,
        S3DownloadLinkMinutes = row.S3DownloadLinkMinutes, OpenMigrations = await migrations.OpenCountAsync(cancellationToken),
        SystemModifiedAt = row.SystemModifiedAt,
    };

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>A file store an extension adds to an environment, as the Admin center lists it.</summary>
[Table("platform_file_store", Type = TableType.Virtual), Caption("File store")]
public class PlatformFileStoreEntry : TableEntity
{
    [Key, Field("id"), Caption("ID")]
    public Guid Id { get; set; }

    [MaxLength(40), Field("environment"), Caption("Environment")]
    public string Environment { get; set; } = string.Empty;

    [MaxLength(250), Field("caption"), Caption("Name")]
    public string Caption { get; set; } = string.Empty;

    [MaxLength(250), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(130), Field("extension_id"), Caption("Extension")]
    public string ExtensionId { get; set; } = string.Empty;

    /// <summary>Whether its extension is still installed in the environment.</summary>
    [Field("available"), Caption("Installed")]
    public bool Available { get; set; }

    /// <summary>Whether the environment keeps its new files there.</summary>
    [Field("active"), Caption("In use")]
    public bool Active { get; set; }

    [Field("detected_at"), Caption("Detected")]
    public DateTimeOffset? DetectedAt { get; set; }
}

/// <summary>"File stores": the stores the extensions of every environment add, with their settings.</summary>
[Page(UsageCategory.Administration), Caption("File stores"), AdminCenterPage]
public class PlatformFileStoreList : ListPage<PlatformFileStoreEntry>
{
    protected override void Build(ListBuilder<PlatformFileStoreEntry> list)
    {
        list.Column(s => s.Environment).Width(180);
        list.Column(s => s.Caption).Width(240);
        list.Column(s => s.ExtensionId).Width(220);
        list.Column(s => s.Available).Width(110);
        list.Column(s => s.Active).Width(100);
        list.Column(s => s.Code);
        list.CardPage<PlatformFileStoreCard>();
        list.OrderBy(s => s.Environment);
    }
}

[Page, Caption("File store"), AdminCenterPage]
public class PlatformFileStoreCard : CardPage<PlatformFileStoreEntry>
{
    protected override void Build(CardBuilder<PlatformFileStoreEntry> card)
    {
        card.Group("General", g =>
        {
            g.Description("Installing the extension only makes the store available: choose it on the environment's card to keep the files there.");
            g.Field(s => s.Caption).ReadOnly();
            g.Field(s => s.Environment).ReadOnly();
            g.Field(s => s.ExtensionId).ReadOnly();
            g.Field(s => s.Code).ReadOnly();
            g.Field(s => s.Available).ReadOnly();
            g.Field(s => s.Active).ReadOnly();
            g.Field(s => s.DetectedAt).ReadOnly();
        });
        card.Part<PlatformFileStoreSettingPart>().Caption("Settings").Link<PlatformFileStoreSetting>(s => s.StoreId, s => s.Id);
    }

    [PageAction("Test connection", Icon = Icon.PlugZap, Promoted = true, Tooltip = "Lists the store with the saved settings and tells whether it answered.")]
    public async Task Test(PlatformFileStoreEntry store, ActionContext<PlatformFileStoreEntry> context, FileStores stores, IAdminCenterAccess access, CancellationToken cancellationToken)
    {
        access.Scope(context.User).RequireStaff();
        await stores.TestAsync(store.Environment, store.Code, cancellationToken);
        context.Message(T("The store answers with these settings."));
    }
}

/// <summary>The extension stores of every environment: only platform staff see them.</summary>
public sealed class PlatformFileStoreSource(FileStores stores, IAdminCenterAccess access) : TableSource<PlatformFileStoreEntry>
{
    public override TableOperations Operations => TableOperations.Read;

    public override bool CanAccess(ICurrentUser user) => access.Scope(user).IsStaff;

    public override async Task<IReadOnlyList<PlatformFileStoreEntry>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var rows = new List<PlatformFileStoreEntry>();
        foreach (var store in await stores.ListAllAsync(cancellationToken))
        {
            if (query.TryGet<Guid>(nameof(PlatformFileStoreEntry.Id), out var id) && store.Id != id) continue;
            if (query.TryGet<string>(nameof(PlatformFileStoreEntry.Environment), out var environment) && store.Environment != environment) continue;
            rows.Add(new PlatformFileStoreEntry
            {
                Id = store.Id, Environment = store.Environment, Caption = store.Caption, Code = store.Code, ExtensionId = store.ExtensionId,
                Available = store.Available, Active = await stores.ActiveCodeAsync(store.Environment, cancellationToken) == store.Code,
                DetectedAt = store.DetectedAt, SystemCreatedAt = store.SystemCreatedAt, SystemModifiedAt = store.SystemModifiedAt,
            });
        }
        return rows;
    }
}

/// <summary>One setting of an extension's file store, as the extension declares it.</summary>
[Table("platform_file_store_setting", Type = TableType.Virtual), Caption("File store setting")]
public class PlatformFileStoreSetting : TableEntity
{
    [Key, Field("store_id"), Caption("Store")]
    public Guid StoreId { get; set; }

    [Key, MaxLength(100), Field("name"), Caption("Code")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(250), Field("caption"), Caption("Setting")]
    public string Caption { get; set; } = string.Empty;

    /// <summary>The value; a secret is write-only and always reads as empty.</summary>
    [MaxLength(2000), Field("value"), Caption("Value")]
    public string? Value { get; set; }

    [Field("secret"), Caption("Secret")]
    public bool Secret { get; set; }

    [Field("required"), Caption("Required")]
    public bool Required { get; set; }

    [Field("has_value"), Caption("Set")]
    public bool HasValue { get; set; }

    [Field("order"), Caption("Order")]
    public int Order { get; set; }
}

/// <summary>The settings of a file store, on its card. A secret is written but never shown.</summary>
[Page, Caption("File store settings"), AdminCenterPage]
public class PlatformFileStoreSettingPart : ListPartPage<PlatformFileStoreSetting>
{
    protected override void Build(ListBuilder<PlatformFileStoreSetting> list)
    {
        list.Column(s => s.Caption).Width(240);
        list.Column(s => s.Value);
        list.Column(s => s.Required).Width(110);
        list.Column(s => s.Secret).Width(100);
        list.Column(s => s.HasValue).Width(90);
        list.OrderBy(s => s.Order);
    }

    [PageAction("Clear value", Icon = Icon.Eraser, Destructive = true, Confirm = "The saved value is deleted.")]
    public async Task Clear(PlatformFileStoreSetting setting, ActionContext<PlatformFileStoreSetting> context, FileStores stores, IAdminCenterAccess access,
        CancellationToken cancellationToken)
    {
        access.Scope(context.User).RequireStaff();
        var store = await PlatformFileStoreSettingSource.StoreAsync(stores, setting.StoreId, cancellationToken);
        await stores.SaveSettingAsync(store.Environment, store.Code, setting.Name, null, cancellationToken);
        context.Message(T("Value deleted."));
    }
}

/// <summary>The settings of the extension stores: only platform staff see and change them.</summary>
public sealed class PlatformFileStoreSettingSource(FileStores stores, IAdminCenterAccess access, ICurrentUser user) : TableSource<PlatformFileStoreSetting>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Modify;

    public override bool CanAccess(ICurrentUser user) => access.Scope(user).IsStaff;

    public override async Task<IReadOnlyList<PlatformFileStoreSetting>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var all = await stores.ListAllAsync(cancellationToken);
        var selected = query.TryGet<Guid>(nameof(PlatformFileStoreSetting.StoreId), out var id) ? all.Where(s => s.Id == id) : all;
        var rows = new List<PlatformFileStoreSetting>();
        foreach (var store in selected)
        {
            var order = 0;
            foreach (var setting in await stores.SettingsAsync(store.Environment, store.Code, cancellationToken))
                rows.Add(new PlatformFileStoreSetting
                {
                    StoreId = store.Id, Name = setting.Name, Caption = setting.Caption, Value = setting.Value, Secret = setting.Secret,
                    Required = setting.Required, HasValue = setting.HasValue, Order = order++,
                });
        }
        return rows;
    }

    public override async Task<PlatformFileStoreSetting> ModifyAsync(PlatformFileStoreSetting row, CancellationToken cancellationToken)
    {
        access.Scope(user).RequireStaff();
        var store = await StoreAsync(stores, row.StoreId, cancellationToken);
        // A secret reads as empty: leaving it empty keeps the saved one ("Clear value" deletes it).
        if (!(row.Secret && string.IsNullOrEmpty(row.Value)))
            await stores.SaveSettingAsync(store.Environment, store.Code, row.Name, row.Value, cancellationToken);
        var query = new TableSourceQuery(new Dictionary<string, object?> { [nameof(PlatformFileStoreSetting.StoreId)] = row.StoreId });
        return (await ReadAsync(query, cancellationToken)).First(s => s.Name == row.Name);
    }

    internal static async Task<EnvironmentFileStore> StoreAsync(FileStores stores, Guid id, CancellationToken cancellationToken)
        => (await stores.ListAllAsync(cancellationToken)).FirstOrDefault(s => s.Id == id)
            ?? throw new PlatformException(T("The file store no longer exists."));
}

/// <summary>
/// A store an environment can choose on its card: those its extensions add. Empty on the card means the platform's store.
/// </summary>
[Table("platform_file_store_option", Type = TableType.Virtual), Caption("File store option")]
public class PlatformFileStoreOption : TableEntity
{
    [Key, MaxLength(250), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(40), Field("environment"), Caption("Environment")]
    public string Environment { get; set; } = string.Empty;

    [MaxLength(250), Field("caption"), Caption("Name")]
    public string Caption { get; set; } = string.Empty;
}

[Page, Caption("File store options"), AdminCenterPage]
public class PlatformFileStoreOptionList : ListPage<PlatformFileStoreOption>
{
    protected override void Build(ListBuilder<PlatformFileStoreOption> list)
    {
        list.Column(o => o.Caption).Width(240);
        list.Column(o => o.Environment).Width(180);
        list.Column(o => o.Code);
    }
}

/// <summary>The installed extension stores of one environment (the relation filters by it).</summary>
public sealed class PlatformFileStoreOptionSource(FileStores stores, IAdminCenterAccess access) : TableSource<PlatformFileStoreOption>
{
    public override TableOperations Operations => TableOperations.Read;

    public override bool CanAccess(ICurrentUser user) => access.Scope(user).IsStaff;

    public override async Task<IReadOnlyList<PlatformFileStoreOption>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var candidates = query.TryGet<string>(nameof(PlatformFileStoreOption.Environment), out var environment)
            ? await stores.OptionsAsync(environment, cancellationToken)
            : await stores.ListAllAsync(cancellationToken);
        return [.. candidates.Where(s => s.Available)
            .Where(s => !query.TryGet<string>(nameof(PlatformFileStoreOption.Code), out var code) || s.Code == code)
            .Select(s => new PlatformFileStoreOption { Code = s.Code, Environment = s.Environment, Caption = s.Caption })];
    }
}

/// <summary>An internal address extensions may call, as the Admin center shows it (<see cref="PrivateNetworkRule"/>).</summary>
[Table("platform_private_network", Type = TableType.Virtual), Caption("Allowed private address")]
public class PlatformPrivateNetworkEntry : TableEntity
{
    [Key, Field("id"), Caption("ID")]
    public Guid Id { get; set; } = Guid.CreateVersion7();

    [MaxLength(255), Field("entry"), Caption("Address")]
    public string Entry { get; set; } = string.Empty;

    /// <summary>The environment it applies to; empty means every environment.</summary>
    [MaxLength(40), Field("environment"), Caption("Environment")]
    [TableRelation<PlatformEnvironment>]
    public string? Environment { get; set; }

    [MaxLength(250), Field("description"), Caption("Description")]
    public string? Description { get; set; }
}

/// <summary>
/// "Private network": the internal addresses (a storage server, a NAS, an internal API) extensions may call. Everything
/// else in a private network stays blocked; loopback and link-local addresses can never be allowed.
/// </summary>
[Page(UsageCategory.Administration), Caption("Private network"), AdminCenterPage]
public class PlatformPrivateNetworkList : ListPage<PlatformPrivateNetworkEntry>
{
    protected override void Build(ListBuilder<PlatformPrivateNetworkEntry> list)
    {
        list.Column(e => e.Entry).Width(260);
        list.Column(e => e.Environment).Width(200);
        list.Column(e => e.Description);
        list.CardPage<PlatformPrivateNetworkCard>();
        list.OrderBy(e => e.Entry);
    }
}

[Page(DelayedInsert = true), Caption("Allowed private address"), AdminCenterPage]
public class PlatformPrivateNetworkCard : CardPage<PlatformPrivateNetworkEntry>
{
    protected override void Build(CardBuilder<PlatformPrivateNetworkEntry> card)
    {
        card.Group("General", g =>
        {
            g.Description("Extensions cannot call private addresses (10.x, 172.16–31.x, 192.168.x, fc00::/7…) unless they are listed here. Every process applies a change within half a minute.");
            g.Field(e => e.Entry).Help("An IP address (10.0.0.5), a CIDR range (10.0.0.0/24) or a host name (nas.example.internal, or *.example.internal for its subdomains). Loopback and link-local addresses are never allowed.");
            g.Field(e => e.Environment).Help("Only this environment's extensions may call it. Empty: every environment.");
            g.Field(e => e.Description).FullWidth();
        });
        card.NewDialog();
    }
}

/// <summary>The private network allow-list: only platform staff see and change it.</summary>
public sealed class PlatformPrivateNetworkSource(PrivateNetworkRules rules, IAdminCenterAccess access, ICurrentUser user) : TableSource<PlatformPrivateNetworkEntry>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override bool CanAccess(ICurrentUser user) => access.Scope(user).IsStaff;

    public override async Task<IReadOnlyList<PlatformPrivateNetworkEntry>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => [.. (await rules.ListAsync(cancellationToken))
            .Where(r => !query.TryGet<string>(nameof(PlatformPrivateNetworkEntry.Environment), out var environment) || r.Environment == environment)
            .Select(Row)];

    public override Task<PlatformPrivateNetworkEntry> InsertAsync(PlatformPrivateNetworkEntry row, CancellationToken cancellationToken) => SaveAsync(row, cancellationToken);

    public override Task<PlatformPrivateNetworkEntry> ModifyAsync(PlatformPrivateNetworkEntry row, CancellationToken cancellationToken) => SaveAsync(row, cancellationToken);

    public override async Task DeleteAsync(PlatformPrivateNetworkEntry row, CancellationToken cancellationToken)
    {
        access.Scope(user).RequireStaff();
        await rules.DeleteAsync(row.Id, cancellationToken);
    }

    private async Task<PlatformPrivateNetworkEntry> SaveAsync(PlatformPrivateNetworkEntry row, CancellationToken cancellationToken)
    {
        access.Scope(user).RequireStaff();
        return Row(await rules.SaveAsync(new PrivateNetworkRule { Id = row.Id, Entry = row.Entry, Environment = row.Environment, Description = row.Description }, cancellationToken));
    }

    private static PlatformPrivateNetworkEntry Row(PrivateNetworkRule rule) => new()
    {
        Id = rule.Id, Entry = rule.Entry, Environment = rule.Environment, Description = rule.Description,
        SystemCreatedAt = rule.SystemCreatedAt, SystemModifiedAt = rule.SystemModifiedAt,
    };
}
