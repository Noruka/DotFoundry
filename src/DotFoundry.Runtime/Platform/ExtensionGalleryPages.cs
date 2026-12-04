using System.ComponentModel.DataAnnotations;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Extensions.Gallery;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Platform;

/// <summary>Qué se puede hacer con una extensión de la galería en este entorno.</summary>
public enum GalleryStatus
{
    [Style(FieldStyle.StandardAccent)] Available,
    [Style(FieldStyle.Favorable)] Installed,
    [Style(FieldStyle.Attention), Caption("Update available")] UpdateAvailable,
    [Style(FieldStyle.Subordinate)] Incompatible,
}

/// <summary>
/// Una extensión publicada en una galería del entorno (03/12/2026): un paquete NuGet que depende de DotFoundry.Sdk. Tabla
/// virtual que se lee de las galerías (<see cref="GalleryPackageSource"/>) y se cruza con lo instalado.
/// </summary>
[Table("gallery_package", Type = TableType.Virtual), Caption("Gallery Extension")]
public class GalleryPackage : TableEntity
{
    [Key, MaxLength(50), Field("feed"), Caption("Feed")]
    public string Feed { get; set; } = string.Empty;

    [Key, MaxLength(100), Field("package_id"), Caption("Extension")]
    public string PackageId { get; set; } = string.Empty;

    [MaxLength(200), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [Field("description"), Caption("Description")]
    public string? Description { get; set; }

    [MaxLength(200), Field("authors"), Caption("Publisher")]
    public string? Authors { get; set; }

    /// <summary>La versión que se instalaría: la compatible más nueva; si ninguna lo es, la más nueva publicada.</summary>
    [MaxLength(50), Field("version"), Caption("Version")]
    public string Version { get; set; } = string.Empty;

    [Field("status"), Caption("Status")]
    public GalleryStatus Status { get; set; }

    [MaxLength(50), Field("installed_version"), Caption("Installed version")]
    public string? InstalledVersion { get; set; }

    /// <summary>El rango de DotFoundry.Sdk que pide esa versión.</summary>
    [MaxLength(100), Field("required_sdk"), Caption("Required SDK")]
    public string? RequiredSdk { get; set; }

    [Field("versions"), Caption("Versions")]
    public int Versions { get; set; }

    [Field("downloads"), Caption("Downloads"), BlankZero]
    public int Downloads { get; set; }

    [Field("published"), Caption("Published")]
    public DateTimeOffset? Published { get; set; }

    [MaxLength(500), Field("project_url"), Caption("Project site")]
    public string? ProjectUrl { get; set; }
}

/// <summary>Una versión publicada de una extensión de la galería.</summary>
[Table("gallery_package_version", Type = TableType.Virtual), Caption("Gallery Extension Version")]
public class GalleryPackageVersion : TableEntity
{
    [Key, MaxLength(50), Field("feed"), Caption("Feed")]
    public string Feed { get; set; } = string.Empty;

    [Key, MaxLength(100), Field("package_id"), Caption("Extension")]
    public string PackageId { get; set; } = string.Empty;

    [Key, MaxLength(50), Field("version"), Caption("Version")]
    public string Version { get; set; } = string.Empty;

    /// <summary>La posición de la versión, de la más nueva (1) a la más antigua: el texto de la versión no ordena bien.</summary>
    [Field("rank"), Caption("No.")]
    public int Rank { get; set; }

    [Field("published"), Caption("Published")]
    public DateTimeOffset? Published { get; set; }

    [MaxLength(100), Field("required_sdk"), Caption("Required SDK")]
    public string? RequiredSdk { get; set; }

    [Field("compatible"), Caption("Compatible")]
    public bool Compatible { get; set; }

    [Field("prerelease"), Caption("Prerelease")]
    public bool Prerelease { get; set; }

    [Field("installed"), Caption("Installed")]
    public bool Installed { get; set; }
}

/// <summary>
/// La galería de extensiones del entorno (03/12/2026): lo que ofrecen las galerías NuGet configuradas en el centro de
/// administración, con «Install» (la versión compatible más nueva), «Update» y «Refresh». La ficha lista las versiones.
/// </summary>
[Page(UsageCategory.Administration), Caption("Extension gallery")]
public class GalleryPackageList : ListPage<GalleryPackage>
{
    protected override void Build(ListBuilder<GalleryPackage> list)
    {
        list.Column(p => p.PackageId).Width(260);
        list.Column(p => p.Name);
        list.Column(p => p.Version).Width(120);
        list.Column(p => p.Status).Control(FieldControl.Badge).Width(170);
        list.Column(p => p.InstalledVersion).Width(160);
        list.Column(p => p.Authors).Width(180);
        list.Column(p => p.Feed).Width(150);
        list.Column(p => p.RequiredSdk).Width(150);
        list.CardPage<GalleryPackageCard>();
        list.OrderBy(p => p.PackageId);
        list.View("Updates", v => v.Where(p => p.Status, "UpdateAvailable"));
        list.View("Not installed", v => v.Where(p => p.Status, "Available"));
    }

    [PageAction("Install", Icon = "download", Promoted = true, Enabled = nameof(CanInstall),
        Tooltip = "Downloads the newest version this platform supports. It is validated in the background and, if valid, installed.")]
    public Task Install(GalleryPackage package, ActionContext<GalleryPackage> context, ExtensionGalleryService gallery, CancellationToken cancellationToken)
        => GalleryActions.InstallAsync(package.Feed, package.PackageId, null, context, gallery, cancellationToken);

    [PageAction("Update", Icon = "circle-arrow-up", Promoted = true, Enabled = nameof(CanUpdate),
        Tooltip = "Downloads the newest compatible version and replaces the installed one. The data stays.")]
    public Task Update(GalleryPackage package, ActionContext<GalleryPackage> context, ExtensionGalleryService gallery, CancellationToken cancellationToken)
        => GalleryActions.InstallAsync(package.Feed, package.PackageId, null, context, gallery, cancellationToken);

    [PageAction("Refresh gallery", Icon = "refresh-cw", Permission = "Read", Tooltip = "Reads the package feeds again and tells what each one answered.")]
    public Task Refresh(ActionContext<GalleryPackage> context, ExtensionGalleryService gallery, CancellationToken cancellationToken)
        => GalleryActions.RefreshAsync(context, gallery, cancellationToken);

    [PageAction("Extensions", Icon = "package", Area = ActionArea.Navigation, Tooltip = "The packages of this environment and their validation.")]
    public void Extensions(ActionContext<GalleryPackage> context) => context.Open<ExtensionPackageList>();

    [PageAction("Package feeds", Icon = "rss", Area = ActionArea.Navigation, Tooltip = "The NuGet feeds extensions are read from, in the admin center.")]
    public void Feeds(ActionContext<GalleryPackage> context) => context.Hyperlink("/admin/package-feeds");

    public bool CanInstall(GalleryPackage package) => package.Status == GalleryStatus.Available;
    public bool CanUpdate(GalleryPackage package) => package.Status == GalleryStatus.UpdateAvailable;
}

[Page, Caption("Gallery extension")]
public class GalleryPackageCard : CardPage<GalleryPackage>
{
    protected override void Build(CardBuilder<GalleryPackage> card)
    {
        card.Editable(_ => false, "Gallery extensions are read from the package feed.");
        card.Group("General", g =>
        {
            g.Field(p => p.Name);
            g.Field(p => p.PackageId);
            g.Field(p => p.Authors);
            g.Field(p => p.Feed);
            g.Field(p => p.Status).Control(FieldControl.Badge);
            g.Field(p => p.Version).Help("The newest version this platform can install.");
            g.Field(p => p.InstalledVersion);
            g.Field(p => p.RequiredSdk).Help("The DotFoundry.Sdk versions the extension was built for. It installs if the SDK of this platform is one of them.");
            g.Field(p => p.Downloads);
            g.Field(p => p.ProjectUrl).Control(FieldControl.Url);
            g.Field(p => p.Description).Control(FieldControl.Textarea).FullWidth();
        });
        card.Part<GalleryVersionPart>().Caption("Versions")
            .Link<GalleryPackageVersion>(v => v.Feed, p => p.Feed).Link<GalleryPackageVersion>(v => v.PackageId, p => p.PackageId);
    }

    [PageAction("Install", Icon = "download", Promoted = true, Enabled = nameof(CanInstall))]
    public Task Install(GalleryPackage package, ActionContext<GalleryPackage> context, ExtensionGalleryService gallery, CancellationToken cancellationToken)
        => GalleryActions.InstallAsync(package.Feed, package.PackageId, null, context, gallery, cancellationToken);

    [PageAction("Update", Icon = "circle-arrow-up", Promoted = true, Enabled = nameof(CanUpdate))]
    public Task Update(GalleryPackage package, ActionContext<GalleryPackage> context, ExtensionGalleryService gallery, CancellationToken cancellationToken)
        => GalleryActions.InstallAsync(package.Feed, package.PackageId, null, context, gallery, cancellationToken);

    public bool CanInstall(GalleryPackage package) => package.Status == GalleryStatus.Available;
    public bool CanUpdate(GalleryPackage package) => package.Status == GalleryStatus.UpdateAvailable;
}

/// <summary>Las versiones de una extensión de la galería, en su ficha; «Install this version» instala una concreta.</summary>
[Page, Caption("Gallery extension versions")]
public class GalleryVersionPart : ListPartPage<GalleryPackageVersion>
{
    protected override void Build(ListBuilder<GalleryPackageVersion> list)
    {
        list.Column(v => v.Version).Width(160);
        list.Column(v => v.Published).Width(170);
        list.Column(v => v.RequiredSdk).Width(160);
        list.Column(v => v.Compatible).Width(120);
        list.Column(v => v.Prerelease).Width(120);
        list.Column(v => v.Installed).Width(110);
        list.OrderBy(v => v.Rank);
    }

    [PageAction("Install this version", Icon = "download", Promoted = true, Enabled = nameof(CanInstall),
        Tooltip = "Installs exactly this version. An older version than the installed one is rejected by the validation.")]
    public Task Install(GalleryPackageVersion version, ActionContext<GalleryPackageVersion> context, ExtensionGalleryService gallery, CancellationToken cancellationToken)
        => GalleryActions.InstallAsync(version.Feed, version.PackageId, version.Version, context, gallery, cancellationToken);

    public bool CanInstall(GalleryPackageVersion version) => version.Compatible && !version.Installed;
}

/// <summary>Lo que hacen las acciones de la galería.</summary>
internal static class GalleryActions
{
    public static async Task InstallAsync(string feed, string packageId, string? version, ActionContext context, ExtensionGalleryService gallery, CancellationToken cancellationToken)
    {
        var package = await PlatformErrors.RunAsync(() => gallery.InstallAsync(feed, packageId, version, cancellationToken));
        context.Message(T("{0} {1} downloaded from {2}. It is validated in the background and installed if it is valid; follow it in Extensions.", package.ExtensionId, package.Version, feed));
    }

    public static async Task RefreshAsync(ActionContext context, ExtensionGalleryService gallery, CancellationToken cancellationToken)
    {
        var contents = await PlatformErrors.RunAsync(() => gallery.BrowseAsync(refresh: true, cancellationToken));
        if (contents.Count == 0)
        {
            context.Message(T("This environment has no package feeds. Add one in the admin center, under Package feeds."));
            return;
        }
        context.Show(T("Package feeds"), string.Join(Environment.NewLine, contents.Select(c => c.Error is null
            ? T("{0}: {1} extension(s).", c.Feed, c.Packages.Count)
            : T("{0}: {1}", c.Feed, c.Error))));
    }

    public static async Task CheckUpdatesAsync(ActionContext context, ExtensionGalleryService gallery, CancellationToken cancellationToken)
    {
        var updates = await PlatformErrors.RunAsync(() => gallery.CheckUpdatesAsync(cancellationToken));
        context.Message(updates.Count == 0
            ? T("The installed extensions are up to date.")
            : T("Updates available: {0}.", string.Join(", ", updates.Select(u => $"{u.ExtensionId} {u.InstalledVersion} → {u.AvailableVersion}"))));
    }

    public static async Task UpdateAsync(ExtensionPackage package, ActionContext context, ExtensionGalleryService gallery, CancellationToken cancellationToken)
    {
        var downloaded = await PlatformErrors.RunAsync(() => gallery.UpdateAsync(package.SystemId, cancellationToken));
        context.Message(T("{0} {1} downloaded from {2}. It is validated in the background and installed if it is valid; follow it in Extensions.", downloaded.ExtensionId, downloaded.Version, downloaded.Source ?? ""));
    }
}

/// <summary>
/// Las extensiones de las galerías del entorno, cruzadas con lo instalado. Solo lectura: se instala con las acciones. Para
/// quien administra el entorno, como la página <i>Extensions</i>.
/// </summary>
public sealed class GalleryPackageSource(ExtensionGalleryService gallery, IAdminCenterAccess access, EnvironmentAccessor session) : TableSource<GalleryPackage>
{
    public override TableOperations Operations => TableOperations.Read;

    public override bool CanAccess(ICurrentUser user) => PlatformErrors.ManagesEnvironment(access, user, session.Current);

    public override async Task<IReadOnlyList<GalleryPackage>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var installed = await gallery.InstalledVersionsAsync(cancellationToken);
        var rows = new List<GalleryPackage>();
        var feeds = await gallery.FeedsAsync(cancellationToken);
        foreach (var feed in feeds)
        {
            if (query.TryGet<string>(nameof(GalleryPackage.Feed), out var wanted) && !string.Equals(wanted, feed.Name, StringComparison.OrdinalIgnoreCase))
                continue;
            var content = await gallery.ReadFeedAsync(feed, refresh: false, cancellationToken);
            rows.AddRange(content.Packages.Select(p => Row(p, feed.IncludePrerelease, installed, gallery.Sdk)));
        }
        return rows;
    }

    public static GalleryPackage Row(GalleryPackageInfo package, bool prerelease, IReadOnlyDictionary<string, string> installed, PlatformSdkVersion sdk)
    {
        var best = package.Best(sdk, prerelease) ?? package.Best(sdk, prerelease: true);
        var shown = best ?? package.Versions.FirstOrDefault(v => v.IsExtension) ?? package.Versions[0];
        installed.TryGetValue(package.Id, out var installedVersion);
        var status = GalleryStatus.Available;
        if (installedVersion is not null)
            status = best is not null && NuGet.Versioning.NuGetVersion.TryParse(installedVersion, out var current) && best.Version > current ? GalleryStatus.UpdateAvailable : GalleryStatus.Installed;
        else if (best is null)
            status = GalleryStatus.Incompatible;
        return new GalleryPackage
        {
            Feed = package.Feed, PackageId = package.Id, Name = string.IsNullOrWhiteSpace(package.Title) ? package.Id : package.Title, Description = package.Description,
            Authors = package.Authors, Version = shown.Version.ToNormalizedString(), Status = status, InstalledVersion = installedVersion, RequiredSdk = shown.SdkText,
            Versions = package.Versions.Count, Downloads = (int)Math.Min(package.Downloads ?? 0, int.MaxValue), Published = shown.Published, ProjectUrl = package.ProjectUrl,
        };
    }
}

/// <summary>Las versiones de una extensión de la galería: se leen con la galería y el paquete del enlace de la ficha.</summary>
public sealed class GalleryPackageVersionSource(ExtensionGalleryService gallery, IAdminCenterAccess access, EnvironmentAccessor session) : TableSource<GalleryPackageVersion>
{
    public override TableOperations Operations => TableOperations.Read;

    public override bool CanAccess(ICurrentUser user) => PlatformErrors.ManagesEnvironment(access, user, session.Current);

    public override async Task<IReadOnlyList<GalleryPackageVersion>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        if (!query.TryGet<string>(nameof(GalleryPackageVersion.Feed), out var feed) || !query.TryGet<string>(nameof(GalleryPackageVersion.PackageId), out var packageId))
            return [];
        var package = await PlatformErrors.RunAsync(() => gallery.FindAsync(feed, packageId, cancellationToken));
        if (package is null)
            return [];
        (await gallery.InstalledVersionsAsync(cancellationToken)).TryGetValue(package.Id, out var installed);
        return [.. package.Versions.Select((v, index) => new GalleryPackageVersion
        {
            Feed = package.Feed, PackageId = package.Id, Version = v.Version.ToNormalizedString(), Rank = index + 1, Published = v.Published, RequiredSdk = v.SdkText,
            Compatible = v.CompatibleWith(gallery.Sdk), Prerelease = v.Version.IsPrerelease,
            Installed = installed is not null && NuGet.Versioning.NuGetVersion.TryParse(installed, out var current) && current == v.Version,
        })];
    }
}
