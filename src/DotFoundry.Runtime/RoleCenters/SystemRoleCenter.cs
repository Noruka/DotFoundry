using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Platform;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.RoleCenters;

// Widgets and Role Center of the system extension: what an administrator sees in an environment with no extension that
// declares another home. Only technical information about the environment: extensions, companies and profiles.

[Caption("Installed extensions")]
public class InstalledExtensionsCue : CueWidget<ExtensionPackage>
{
    protected override void Build(CueBuilder<ExtensionPackage> cue) => cue
        .Where(p => p.Status, FilterOperator.Equals, PackageStatus.Installed)
        .Icon(Icon.Blocks)
        .Description("Loaded in this tenant")
        .OpensPage<ExtensionPackageList>();
}

[Caption("Pending packages")]
public class PendingPackagesCue : CueWidget<ExtensionPackage>
{
    protected override void Build(CueBuilder<ExtensionPackage> cue) => cue
        .Where(p => p.Status, FilterOperator.In, new object[] { PackageStatus.Uploaded, PackageStatus.Validating })
        .Icon(Icon.Clock)
        .Description("Waiting for validation")
        .OpensPage<ExtensionPackageList>();
}

[Caption("Companies")]
public class CompaniesCue : CueWidget<Company>
{
    protected override void Build(CueBuilder<Company> cue) => cue
        .Icon(Icon.Building)
        .Description("In this environment")
        .OpensPage<CompanyList>();
}

[Caption("Profiles")]
public class ProfilesCue : CueWidget<Profile>
{
    protected override void Build(CueBuilder<Profile> cue) => cue
        .Icon(Icon.Users)
        .Description("Role centers in use")
        .OpensPage<ProfileList>();
}

[Caption("Packages by status")]
public class PackagesByStatusChart : ChartWidget<ExtensionPackage>
{
    protected override void Build(ChartBuilder<ExtensionPackage> chart) => chart
        .GroupBy(p => p.Status)
        .Kind(ChartKind.Donut)
        .Icon(Icon.ChartPie)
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
        list.Icon(Icon.Package).OpensPage<ExtensionPackageList>();
    }
}

[Caption("System")]
public class SystemLinks : LinksWidget
{
    protected override void Build(LinksBuilder links) => links
        .Icon(Icon.Settings)
        .Page<ExtensionPackageList>("Extensions", Icon.Package, "Install and manage packages")
        .Page<CompanyList>("Companies", Icon.Building, "The companies of this environment")
        .Page<ProfileList>("Profiles", Icon.Users, "Who opens which role center")
        .Page<JobQueue.JobQueueEntryList>("Job queue", "clock", "The scheduled jobs of this environment")
        // Environments, organizations and platform operations live in the admin center.
        .Url("/admin/", "Admin center", Icon.Shield, "Environments, organizations, members and platform operations");
}

/// <summary>The platform administrator's home; its profile is the default if no extension declares another.</summary>
[Profile("ADMINISTRATOR", Caption = "Platform Administrator"), Caption("Platform Administrator")]
public class AdministratorRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter)
    {
        // Six KPIs in two rows of three, wide enough for their captions at 1280 px; the rest starts below them.
        roleCenter.Widget<InstalledExtensionsCue>().Size(4, 3);
        roleCenter.Widget<PendingPackagesCue>().Size(4, 3);
        roleCenter.Widget<CompaniesCue>().Size(4, 3);
        roleCenter.Widget<ProfilesCue>().Size(4, 3);
        roleCenter.Widget<Email.FailedEmailsCue>().Size(4, 3);
        roleCenter.Widget<JobQueue.JobQueueErrorsCue>().Size(4, 3);
        roleCenter.Widget<LatestPackagesList>().At(1, 7).Size(5, 7);
        roleCenter.Widget<PackagesByStatusChart>().At(6, 7).Size(4, 7);
        roleCenter.Widget<SystemLinks>().At(10, 7).Size(3, 7);
    }
}
