using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Platform;

/// <summary>
/// Extensiones del entorno como página de la plataforma (15/10/2026):
/// la lista de paquetes subidos o descargados de una galería (03/12/2026: «Extension gallery», «Check for updates», «Update»), con «Upload» (pide el .nupkg), «Install», «Uninstall», «Validate» y el informe de
/// validación. Se relee sola mientras un paquete se valida. Solo para administradores (<see cref="ExtensionPackageSource"/>).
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

    [PageAction("Upload", Icon = "upload", Promoted = true, Accept = ".nupkg", MaxFileSize = ExtensionPackageService.MaxPackageSize,
        Tooltip = "Upload a .nupkg built from an extension project. It is validated in the background and can then be installed.")]
    public Task Upload(ActionFile file, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.UploadAsync(file, context, packages, cancellationToken);

    [PageAction("Install", Icon = "download", Promoted = true, Enabled = nameof(CanInstall))]
    public Task Install(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.InstallAsync(package, context, packages, cancellationToken);

    [PageAction("Uninstall", Icon = "package-minus", Promoted = true, Enabled = nameof(CanUninstall), Destructive = true,
        Confirm = "Its pages disappear and its tables keep their data. You can install it again later.")]
    public Task Uninstall(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.UninstallAsync(package, context, packages, cancellationToken);

    [PageAction("Uninstall with dependents", Icon = "package-x", Enabled = nameof(CanUninstall), Destructive = true,
        Confirm = "It also uninstalls the extensions that depend on it. Their pages disappear and their tables keep their data.")]
    public Task UninstallWithDependents(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.UninstallAsync(package, context, packages, cancellationToken, withDependents: true);

    [PageAction("Update", Icon = "circle-arrow-up", Promoted = true, Enabled = nameof(CanUpdate),
        Tooltip = "Downloads the newer version found in the package feeds and replaces this one. The data stays.")]
    public Task Update(ExtensionPackage package, ActionContext<ExtensionPackage> context, Extensions.Gallery.ExtensionGalleryService gallery, CancellationToken cancellationToken)
        => GalleryActions.UpdateAsync(package, context, gallery, cancellationToken);

    [PageAction("Check for updates", Icon = "refresh-cw", Tooltip = "Looks in the package feeds for newer compatible versions of the installed extensions. It also runs every day.")]
    public Task CheckUpdates(ActionContext<ExtensionPackage> context, Extensions.Gallery.ExtensionGalleryService gallery, CancellationToken cancellationToken)
        => GalleryActions.CheckUpdatesAsync(context, gallery, cancellationToken);

    [PageAction("Extension gallery", Icon = "store", Area = ActionArea.Navigation, Tooltip = "The extensions published in the package feeds of this environment.")]
    public void Gallery(ActionContext<ExtensionPackage> context) => context.Open<GalleryPackageList>();

    [PageAction("Validate", Icon = "shield-check", Enabled = nameof(CanValidate))]
    public Task Validate(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.ValidateAsync(package, context, packages, cancellationToken);

    [PageAction("Validation report", Icon = "file-text", Area = ActionArea.Reports, Enabled = nameof(HasReport))]
    public void Report(ExtensionPackage package, ActionContext<ExtensionPackage> context) => ExtensionPackageActions.ShowReport(package, context);

    /// <summary>Las validaciones son operaciones de la plataforma: se ven en el centro de administración (26/11/2026).</summary>
    [PageAction("Operations", Icon = "clock", Area = ActionArea.Navigation, Tooltip = "Validations and other platform operations, in the admin center.")]
    public void Jobs(ActionContext<ExtensionPackage> context) => context.Hyperlink("/admin/operations");

    public bool CanInstall(ExtensionPackage package) => ExtensionPackageActions.CanInstall(package);
    public bool CanUninstall(ExtensionPackage package) => package.Status == PackageStatus.Installed;
    public bool CanValidate(ExtensionPackage package) => ExtensionPackageActions.CanValidate(package);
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
        card.Group("Validation report", g => g.Field(p => p.Report).Control(FieldControl.Textarea).ReadOnly().FullWidth());
        card.RefreshWhile(ExtensionPackageActions.Pending);
    }

    [PageAction("Install", Icon = "download", Promoted = true, Enabled = nameof(CanInstall))]
    public Task Install(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.InstallAsync(package, context, packages, cancellationToken);

    [PageAction("Uninstall", Icon = "package-minus", Promoted = true, Enabled = nameof(CanUninstall), Destructive = true,
        Confirm = "Its pages disappear and its tables keep their data. You can install it again later.")]
    public Task Uninstall(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.UninstallAsync(package, context, packages, cancellationToken);

    [PageAction("Uninstall with dependents", Icon = "package-x", Enabled = nameof(CanUninstall), Destructive = true,
        Confirm = "It also uninstalls the extensions that depend on it. Their pages disappear and their tables keep their data.")]
    public Task UninstallWithDependents(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.UninstallAsync(package, context, packages, cancellationToken, withDependents: true);

    [PageAction("Update", Icon = "circle-arrow-up", Promoted = true, Enabled = nameof(CanUpdate),
        Tooltip = "Downloads the newer version found in the package feeds and replaces this one. The data stays.")]
    public Task Update(ExtensionPackage package, ActionContext<ExtensionPackage> context, Extensions.Gallery.ExtensionGalleryService gallery, CancellationToken cancellationToken)
        => GalleryActions.UpdateAsync(package, context, gallery, cancellationToken);

    [PageAction("Validate", Icon = "shield-check", Enabled = nameof(CanValidate))]
    public Task Validate(ExtensionPackage package, ActionContext<ExtensionPackage> context, ExtensionPackageService packages, CancellationToken cancellationToken)
        => ExtensionPackageActions.ValidateAsync(package, context, packages, cancellationToken);

    public bool CanInstall(ExtensionPackage package) => ExtensionPackageActions.CanInstall(package);
    public bool CanUninstall(ExtensionPackage package) => package.Status == PackageStatus.Installed;
    public bool CanValidate(ExtensionPackage package) => ExtensionPackageActions.CanValidate(package);
    public bool CanUpdate(ExtensionPackage package) => ExtensionPackageActions.CanUpdate(package);
}

/// <summary>Lo que hacen las acciones de la lista y de la ficha de extensiones.</summary>
internal static class ExtensionPackageActions
{
    public static bool Pending(ExtensionPackage package) => package.Status is PackageStatus.Uploaded or PackageStatus.Validating;

    public static bool CanInstall(ExtensionPackage package) => package.Status is PackageStatus.Valid or PackageStatus.Failed or PackageStatus.Uninstalled;

    public static bool CanUpdate(ExtensionPackage package) => package.Status == PackageStatus.Installed && !string.IsNullOrEmpty(package.AvailableVersion);

    public static bool CanValidate(ExtensionPackage package) => package.Status is PackageStatus.Invalid or PackageStatus.Failed or PackageStatus.Valid or PackageStatus.Uninstalled;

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
/// El origen de los paquetes: no se insertan a mano (se suben con «Upload») ni se editan; borrar pasa por
/// <see cref="ExtensionPackageService.DeleteAsync"/> (un paquete instalado no se borra). Para el personal de la plataforma y los propietarios de la organización del
/// entorno (Shiruka, 26/11/2026: las extensiones siguen por entorno).
/// </summary>
public sealed class ExtensionPackageSource(ExtensionPackageService packages, IAdminCenterAccess access, EnvironmentAccessor session) : TableSource<ExtensionPackage>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Delete;

    public override bool CanAccess(ICurrentUser user) => PlatformErrors.ManagesEnvironment(access, user, session.Current);

    public override Task DeleteAsync(ExtensionPackage row, CancellationToken cancellationToken)
        => PlatformErrors.RunAsync(() => packages.DeleteAsync(row.SystemId, cancellationToken));
}
