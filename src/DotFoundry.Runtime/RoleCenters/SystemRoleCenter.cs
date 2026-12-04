using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Platform;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.RoleCenters;

// Widgets y Role Center de la extensión de sistema: lo que ve un administrador en un entorno sin extensiones que declaren
// otro inicio. Solo información técnica del entorno (Shiruka, 25/11/2026): extensiones, empresas y perfiles.

[Caption("Installed extensions")]
public class InstalledExtensionsCue : CueWidget<ExtensionPackage>
{
    protected override void Build(CueBuilder<ExtensionPackage> cue) => cue
        .Where(p => p.Status, FilterOperator.Equals, PackageStatus.Installed)
        .Icon("blocks")
        .Description("Loaded in this tenant")
        .OpensPage<ExtensionPackageList>();
}

[Caption("Pending packages")]
public class PendingPackagesCue : CueWidget<ExtensionPackage>
{
    protected override void Build(CueBuilder<ExtensionPackage> cue) => cue
        .Where(p => p.Status, FilterOperator.In, new object[] { PackageStatus.Uploaded, PackageStatus.Validating })
        .Icon("clock")
        .Description("Waiting for validation")
        .OpensPage<ExtensionPackageList>();
}

[Caption("Companies")]
public class CompaniesCue : CueWidget<Company>
{
    protected override void Build(CueBuilder<Company> cue) => cue
        .Icon("building")
        .Description("In this environment")
        .OpensPage<CompanyList>();
}

[Caption("Profiles")]
public class ProfilesCue : CueWidget<Profile>
{
    protected override void Build(CueBuilder<Profile> cue) => cue
        .Icon("users")
        .Description("Role centers in use")
        .OpensPage<ProfileList>();
}

[Caption("Packages by status")]
public class PackagesByStatusChart : ChartWidget<ExtensionPackage>
{
    protected override void Build(ChartBuilder<ExtensionPackage> chart) => chart
        .GroupBy(p => p.Status)
        .Kind(ChartKind.Donut)
        .Icon("chart-pie")
        .OpensPage<ExtensionPackageList>();
}

[Caption("Latest packages")]
public class LatestPackagesList : ListWidget<ExtensionPackage>
{
    protected override void Build(ListWidgetBuilder<ExtensionPackage> list)
    {
        list.Column(p => p.Name);
        list.Column(p => p.Version);
        list.Column(p => p.Status);
        list.OrderBy(p => p.UploadedAt, descending: true);
        list.Take(5);
        list.Icon("package").OpensPage<ExtensionPackageList>();
    }
}

[Caption("System")]
public class SystemLinks : LinksWidget
{
    protected override void Build(LinksBuilder links) => links
        .Icon("settings")
        .Page<ExtensionPackageList>("Extensions", "package", "Install and manage packages")
        .Page<CompanyList>("Companies", "building", "The companies of this environment")
        .Page<ProfileList>("Profiles", "users", "Who opens which role center")
        .Page<JobQueue.JobQueueEntryList>("Job queue", "clock", "The scheduled jobs of this environment")
        // Los entornos, las organizaciones y las operaciones de la plataforma están en el centro de administración (26/11/2026).
        .Url("/admin/", "Admin center", "shield", "Environments, organizations, members and platform operations");
}

/// <summary>Inicio del administrador de la plataforma; su perfil es el que queda por defecto si ninguna extensión declara otro.</summary>
[Profile("ADMINISTRATOR", Caption = "Platform Administrator"), Caption("Platform Administrator")]
public class AdministratorRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter)
    {
        roleCenter.Widget<InstalledExtensionsCue>();
        roleCenter.Widget<PendingPackagesCue>();
        roleCenter.Widget<CompaniesCue>();
        roleCenter.Widget<ProfilesCue>();
        roleCenter.Widget<Email.FailedEmailsCue>();
        roleCenter.Widget<JobQueue.JobQueueErrorsCue>();
        roleCenter.Widget<LatestPackagesList>().At(1, 4).Size(5, 7);
        roleCenter.Widget<PackagesByStatusChart>().At(6, 4).Size(4, 7);
        roleCenter.Widget<SystemLinks>().At(10, 4).Size(3, 7);
    }
}
