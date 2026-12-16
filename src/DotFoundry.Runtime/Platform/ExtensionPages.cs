using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Platform;

/// <summary>
/// The environment's extensions as a platform page: the list of packages uploaded or downloaded from a gallery ("Extension
/// gallery", "Check for updates", "Update"), with "Upload" (asks for the .nupkg), "Install", "Uninstall", "Validate" and
/// the validation report. Reloads itself while a package is being validated. Administrators only
/// (<see cref="ExtensionPackageSource"/>).
/// </summary>
[Page(UsageCategory.Administration), Caption("Extensions")]
public class ExtensionPackageList : ListPage<ExtensionPackage>
{
    protected override void Build(ListBuilder<ExtensionPackage> list)
    {
        list.Column(p => p.Name);
        list.Column(p => p.ExtensionId).Width(220);
        list.Column(p => p.Version).Width(110);
        list.Column(p => p.Status).Control(FieldControl.Badge).Width(130);
        list.Column(p => p.FileName).Width(220);
        list.Column(p => p.UploadedAt).Width(170);
        list.Column(p => p.InstalledAt).Width(170);
        list.Column(p => p.Source).Width(150);
        list.Column(p => p.AvailableVersion).Width(160);
        list.CardPage<ExtensionPackageCard>();
        list.OrderBy(p => p.UploadedAt, descending: true);
        list.View("Installed", v => v.Where(p => p.Status, "Installed"));
        list.View("Updates", v => v.Where(p => p.Status, "Installed").Where(p => p.AvailableVersion, "<>''"));
        list.RefreshWhile(ExtensionPackageActions.Pending);
    }

    [PageAction("Upload", Icon = Icon.Upload, Promoted = true, Accept = ".nupkg", MaxFileSize = ExtensionPackageService.MaxPackageSize,
        Tooltip = "Upload a .nupkg built from an extension project. It is validated in the background and can then be installed.")]
    public Task Upload(ActionFile file, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.UploadAsync(file, context, packages, cancellationToken);

    [PageAction("Install", Icon = Icon.Download, Promoted = true, Enabled = nameof(CanInstall))]
    public Task Install(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.InstallAsync(package, context, packages, cancellationToken);

    [PageAction("Uninstall", Icon = Icon.PackageMinus, Promoted = true, Enabled = nameof(CanUninstall), Destructive = true,
        Confirm = "Its pages disappear and its tables keep their data. You can install it again later.")]
    public Task Uninstall(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.UninstallAsync(package, context, packages, cancellationToken);

    [PageAction("Uninstall with dependents", Icon = Icon.PackageX, Enabled = nameof(CanUninstall), Destructive = true,
        Confirm = "It also uninstalls the extensions that depend on it. Their pages disappear and their tables keep their data.")]
    public Task UninstallWithDependents(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.UninstallAsync(package, context, packages, cancellationToken, withDependents: true);

    [PageAction("Update", Icon = Icon.CircleArrowUp, Promoted = true, Enabled = nameof(CanUpdate),
        Tooltip = "Downloads the newer version found in the package feeds and replaces this one. The data stays.")]
    public Task Update(ExtensionPackage package, ActionContext<ExtensionPackage> context, Extensions.Gallery.ExtensionGalleryService gallery, CancellationToken cancellationToken)
        => GalleryActions.UpdateAsync(package, context, gallery, cancellationToken);

    [PageAction("Check for updates", Icon = Icon.RefreshCw, Tooltip = "Looks in the package feeds for newer compatible versions of the installed extensions. It also runs every day.")]
    public Task CheckUpdates(ActionContext<ExtensionPackage> context, Extensions.Gallery.ExtensionGalleryService gallery, CancellationToken cancellationToken)
        => GalleryActions.CheckUpdatesAsync(context, gallery, cancellationToken);

    [PageAction("Extension gallery", Icon = Icon.Store, Area = ActionArea.Navigation, Tooltip = "The extensions published in the package feeds of this environment.")]
    public void Gallery(ActionContext<ExtensionPackage> context) => context.Open<GalleryPackageList>();

    [PageAction("Consent to libraries", Icon = Icon.ShieldAlert, Promoted = true, Enabled = nameof(CanConsent), Destructive = true,
        Tooltip = "Accepts, for this package version, every bundled library the validation report flags for using APIs outside the extension allow-list.",
        Confirm = "These libraries will run with APIs extensions cannot use (files, network, reflection…). Consent only if you trust the package and its dependencies. A new version asks again.")]
    public Task Consent(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, ExtensionValidator validator, CancellationToken cancellationToken)
        => ExtensionPackageActions.ConsentAsync(package, context, packages, validator, cancellationToken);

    [PageAction("Validate", Icon = Icon.ShieldCheck, Enabled = nameof(CanValidate))]
    public Task Validate(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.ValidateAsync(package, context, packages, cancellationToken);

    [PageAction("Validation report", Icon = Icon.FileText, Area = ActionArea.Reports, Enabled = nameof(HasReport))]
    public void Report(ExtensionPackage package, ActionContext<ExtensionPackage> context) => ExtensionPackageActions.ShowReport(package, context);

    /// <summary>Validations are platform operations: they are shown in the admin center.</summary>
    [PageAction("Operations", Icon = Icon.Clock, Area = ActionArea.Navigation, Tooltip = "Validations and other platform operations, in the admin center.")]
    public void Jobs(ActionContext<ExtensionPackage> context) => context.Hyperlink("/admin/operations");

    public bool CanInstall(ExtensionPackage package) => ExtensionPackageActions.CanInstall(package);
    public bool CanUninstall(ExtensionPackage package) => package.Status == PackageStatus.Installed;
    public bool CanValidate(ExtensionPackage package) => ExtensionPackageActions.CanValidate(package);
    public bool CanConsent(ExtensionPackage package) => package.Status == PackageStatus.NeedsConsent;
    public bool CanUpdate(ExtensionPackage package) => ExtensionPackageActions.CanUpdate(package);
    public bool HasReport(ExtensionPackage package) => package.Report is not null;
}

[Page, Caption("Extension")]
public class ExtensionPackageCard : CardPage<ExtensionPackage>
{
    protected override void Build(CardBuilder<ExtensionPackage> card)
    {
        card.Group("General", g =>
        {
            g.Field(p => p.Name).ReadOnly();
            g.Field(p => p.ExtensionId).ReadOnly();
            g.Field(p => p.Version).ReadOnly();
            g.Field(p => p.Status).Control(FieldControl.Badge);
            g.Field(p => p.FileName).ReadOnly();
            g.Field(p => p.UploadedAt).ReadOnly();
            g.Field(p => p.InstalledAt).ReadOnly();
        });
        card.Group("Gallery", g =>
        {
            g.Field(p => p.Source).ReadOnly().Help("The package feed it was downloaded from. Empty, it was uploaded by hand.");
            g.Field(p => p.AvailableVersion).ReadOnly().Help("A newer version this platform supports, found in the package feeds.");
            g.Field(p => p.AvailableFrom).ReadOnly();
            g.Field(p => p.UpdateCheckedAt).ReadOnly();
        });
        card.Group("Library consent", g =>
        {
            g.Field(p => p.ConsentedBy).ReadOnly().Help("Platform staff who accepted the bundled libraries that use APIs outside the extension allow-list.");
            g.Field(p => p.ConsentedAt).ReadOnly();
            g.Field(p => p.LibraryConsent).Control(FieldControl.Textarea).ReadOnly().FullWidth().Help("Each library with its SHA-256 and the findings accepted for this package version.");
        });
        card.Group("Validation report", g => g.Field(p => p.Report).Control(FieldControl.Textarea).ReadOnly().FullWidth());
        card.RefreshWhile(ExtensionPackageActions.Pending);
    }

    [PageAction("Install", Icon = Icon.Download, Promoted = true, Enabled = nameof(CanInstall))]
    public Task Install(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.InstallAsync(package, context, packages, cancellationToken);

    [PageAction("Uninstall", Icon = Icon.PackageMinus, Promoted = true, Enabled = nameof(CanUninstall), Destructive = true,
        Confirm = "Its pages disappear and its tables keep their data. You can install it again later.")]
    public Task Uninstall(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.UninstallAsync(package, context, packages, cancellationToken);

    [PageAction("Uninstall with dependents", Icon = Icon.PackageX, Enabled = nameof(CanUninstall), Destructive = true,
        Confirm = "It also uninstalls the extensions that depend on it. Their pages disappear and their tables keep their data.")]
    public Task UninstallWithDependents(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.UninstallAsync(package, context, packages, cancellationToken, withDependents: true);

    [PageAction("Update", Icon = Icon.CircleArrowUp, Promoted = true, Enabled = nameof(CanUpdate),
        Tooltip = "Downloads the newer version found in the package feeds and replaces this one. The data stays.")]
    public Task Update(ExtensionPackage package, ActionContext<ExtensionPackage> context, Extensions.Gallery.ExtensionGalleryService gallery, CancellationToken cancellationToken)
        => GalleryActions.UpdateAsync(package, context, gallery, cancellationToken);

    [PageAction("Consent to libraries", Icon = Icon.ShieldAlert, Promoted = true, Enabled = nameof(CanConsent), Destructive = true,
        Tooltip = "Accepts, for this package version, every bundled library the validation report flags for using APIs outside the extension allow-list.",
        Confirm = "These libraries will run with APIs extensions cannot use (files, network, reflection…). Consent only if you trust the package and its dependencies. A new version asks again.")]
    public Task Consent(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, ExtensionValidator validator, CancellationToken cancellationToken)
        => ExtensionPackageActions.ConsentAsync(package, context, packages, validator, cancellationToken);

    [PageAction("Validate", Icon = Icon.ShieldCheck, Enabled = nameof(CanValidate))]
    public Task Validate(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.ValidateAsync(package, context, packages, cancellationToken);

    public bool CanInstall(ExtensionPackage package) => ExtensionPackageActions.CanInstall(package);
    public bool CanUninstall(ExtensionPackage package) => package.Status == PackageStatus.Installed;
    public bool CanValidate(ExtensionPackage package) => ExtensionPackageActions.CanValidate(package);
    public bool CanConsent(ExtensionPackage package) => package.Status == PackageStatus.NeedsConsent;
    public bool CanUpdate(ExtensionPackage package) => ExtensionPackageActions.CanUpdate(package);
}

/// <summary>What the extension list and card actions do.</summary>
internal static class ExtensionPackageActions
{
    public static bool Pending(ExtensionPackage package) => package.Status is PackageStatus.Uploaded or PackageStatus.Validating;

    public static bool CanInstall(ExtensionPackage package) => package.Status is PackageStatus.Valid or PackageStatus.Failed or PackageStatus.Uninstalled;

    public static bool CanUpdate(ExtensionPackage package) => package.Status == PackageStatus.Installed && !string.IsNullOrEmpty(package.AvailableVersion);

    public static bool CanValidate(ExtensionPackage package) => package.Status is PackageStatus.Invalid or PackageStatus.Failed or PackageStatus.Valid or PackageStatus.Uninstalled or PackageStatus.NeedsConsent;

    public static async Task ConsentAsync(ExtensionPackage package, ActionContext context, ExtensionPackageService packages, ExtensionValidator validator, CancellationToken cancellationToken)
    {
        await PlatformErrors.RunAsync(() => packages.ConsentToLibrariesAsync(package.SystemId, validator, cancellationToken));
        context.Message(T("Consent recorded; validating again in the background."));
    }

    public static async Task UploadAsync(ActionFile file, ActionContext context, ExtensionPackageService packages, CancellationToken cancellationToken)
    {
        await using var content = file.OpenRead();
        await PlatformErrors.RunAsync(() => packages.UploadAsync(file.Name, content, cancellationToken));
        context.Message(T("{0} uploaded; validating in the background.", file.Name));
    }

    public static async Task InstallAsync(ExtensionPackage package, ActionContext context, ExtensionPackageService packages, CancellationToken cancellationToken)
    {
        await PlatformErrors.RunAsync(() => packages.InstallAsync(package.SystemId, cancellationToken));
        context.Message(T("Extension installed. Its pages are now in Ctrl+K."));
    }

    public static async Task UninstallAsync(ExtensionPackage package, ActionContext context, ExtensionPackageService packages, CancellationToken cancellationToken, bool withDependents = false)
    {
        var removed = await PlatformErrors.RunAsync(() => packages.UninstallAsync(package.SystemId, withDependents, cancellationToken));
        context.Message(removed.Count > 1 ? T("Uninstalled: {0}.", string.Join(", ", removed)) : T("Extension uninstalled."));
    }

    public static async Task ValidateAsync(ExtensionPackage package, ActionContext context, ExtensionPackageService packages, CancellationToken cancellationToken)
    {
        await PlatformErrors.RunAsync(() => packages.RevalidateAsync(package.SystemId, cancellationToken));
        context.Message(T("Validation queued."));
    }

    public static void ShowReport(ExtensionPackage package, ActionContext context)
        => context.Show(T("Validation report · {0} {1}", package.ExtensionId, package.Version), package.Report ?? string.Empty);
}

/// <summary>
/// The package source: packages are not inserted manually (they are uploaded with "Upload") or edited; deleting goes
/// through <see cref="ExtensionPackageService.DeleteAsync"/> (an installed package cannot be deleted). For platform staff
/// and the owners of the environment's organization (extensions are per environment).
/// </summary>
public sealed class ExtensionPackageSource(ExtensionPackageService packages, IAdminCenterAccess access, EnvironmentAccessor session) : TableSource<ExtensionPackage>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Delete;

    public override bool CanAccess(ICurrentUser user) => PlatformErrors.ManagesEnvironment(access, user, session.Current);

    public override Task DeleteAsync(ExtensionPackage row, CancellationToken cancellationToken)
        => PlatformErrors.RunAsync(() => packages.DeleteAsync(row.SystemId, cancellationToken));
}
