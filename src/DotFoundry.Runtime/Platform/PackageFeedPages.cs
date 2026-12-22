using System.ComponentModel.DataAnnotations;
using DotFoundry.ControlPlane;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensions.Gallery;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Platform;

/// <summary>
/// A package feed in the admin center: a virtual table over the control plane's <see cref="PackageFeed"/>
/// (<see cref="PlatformPackageFeedSource"/>). The password is write-only: it is never returned.
/// </summary>
[Table("platform_package_feed", Type = TableType.Virtual), Caption("Package Feed")]
public class PlatformPackageFeed : TableEntity
{
    [Key, MaxLength(50), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(500), Field("url"), Caption("Address")]
    public string Url { get; set; } = string.Empty;

    /// <summary>The organization whose environments use the feed; empty means every environment of the platform.</summary>
    [MaxLength(40), Field("customer_code"), Caption("Organization")]
    [TableRelation<PlatformCustomer>(DisplayField = nameof(PlatformCustomer.Name))]
    public string? CustomerCode { get; set; }

    [Field("enabled"), Caption("Enabled")]
    public bool Enabled { get; set; } = true;

    [MaxLength(200), Field("user_name"), Caption("User name")]
    public string? UserName { get; set; }

    /// <summary>Write-only: a new password or token. It is stored encrypted.</summary>
    [MaxLength(2000), Field("password"), Caption("Password or token")]
    public string? Password { get; set; }

    [Field("has_password"), Caption("Has credentials")]
    public bool HasPassword { get; set; }

    [MaxLength(200), Field("search_query"), Caption("Search")]
    public string? SearchQuery { get; set; }

    [Field("include_prerelease"), Caption("Include prerelease")]
    public bool IncludePrerelease { get; set; }
}

/// <summary>
/// The NuGet feeds environments install extensions from: nuget.org and private ones (Azure DevOps Artifacts, GitHub
/// Packages, a self-hosted server). Platform staff see all of them; an owner sees the shared ones (read-only) and those
/// of their organizations.
/// </summary>
[Page(UsageCategory.Administration), Caption("Package feeds"), AdminCenterPage]
public class PlatformPackageFeedList : ListPage<PlatformPackageFeed>
{
    protected override void Build(ListBuilder<PlatformPackageFeed> list)
    {
        list.Column(f => f.Name).Width(200);
        list.Column(f => f.Url);
        list.Column(f => f.CustomerCode).Width(200);
        list.Column(f => f.Enabled).Width(110);
        list.Column(f => f.HasPassword).Width(150);
        list.Column(f => f.SearchQuery).Width(240);
        list.Column(f => f.IncludePrerelease).Width(160);
        list.CardPage<PlatformPackageFeedCard>();
        list.OrderBy(f => f.Name);
    }

    [PageAction("Add nuget.org", Icon = Icon.Plus, Promoted = true,
        Tooltip = "Adds the public NuGet gallery for every environment. Only the packages tagged dotfoundry-extension that depend on DotFoundry.Sdk are offered.")]
    public Task AddNuGetOrg(ActionContext<PlatformPackageFeed> context, PackageFeedService feeds, IAdminCenterAccess access, CancellationToken cancellationToken)
        => PackageFeedActions.AddNuGetOrgAsync(context, feeds, access, cancellationToken);

    [PageAction("Test connection", Icon = Icon.PlugZap, Promoted = true, Permission = "Read", Tooltip = "Calls the feed with its credentials and tells what it answered.")]
    public Task Test(PlatformPackageFeed feed, ActionContext<PlatformPackageFeed> context, PackageFeedService feeds, CancellationToken cancellationToken)
        => PackageFeedActions.TestAsync(feed, context, feeds, cancellationToken);
}

[Page(DelayedInsert = true), Caption("Package feed"), AdminCenterPage]
public class PlatformPackageFeedCard : CardPage<PlatformPackageFeed>
{
    protected override void Build(CardBuilder<PlatformPackageFeed> card)
    {
        card.Group("General", g =>
        {
            g.Field(f => f.Name).Editable<PlatformPackageFeed>(f => f.SystemCreatedAt == default)
                .Help("2 to 50 letters, digits, dots, hyphens or underscores. Installed packages remember it as their source.");
            g.Field(f => f.Url).Control(FieldControl.Url).FullWidth()
                .Help("The NuGet v3 service index. nuget.org: https://api.nuget.org/v3/index.json. Azure DevOps: https://pkgs.dev.azure.com/{organization}/{project}/_packaging/{feed}/nuget/v3/index.json.");
            g.Field(f => f.CustomerCode).Help("Only the environments of this organization use the feed. Empty, every environment of the platform (platform staff only).");
            g.Field(f => f.Enabled);
        });
        card.Group("Credentials", g =>
        {
            g.Description("Only for a private feed. With Azure DevOps, any user name and a personal access token with the Packaging (Read) scope as the password.");
            g.Field(f => f.UserName);
            g.Field(f => f.Password).Control(FieldControl.Password).Help("Write a new password or token to set it. It is stored encrypted and never shown.");
            g.Field(f => f.HasPassword).ReadOnly();
        });
        card.Group("Extensions", g =>
        {
            g.Field(f => f.SearchQuery).Help("What is searched in the feed to list extensions, in NuGet search syntax (tags:dotfoundry-extension). Empty, every package of the feed: the usual for a private feed. Only packages that depend on DotFoundry.Sdk are offered.");
            g.Field(f => f.IncludePrerelease).Help("Offer prerelease versions (1.2.0-beta) as the version to install and as updates.");
        });
        card.NewDialog(f => f.Name, f => f.Url, f => f.CustomerCode, f => f.UserName, f => f.Password);
    }

    [PageAction("Test connection", Icon = Icon.PlugZap, Promoted = true, Permission = "Read", Tooltip = "Calls the feed with its credentials and tells what it answered.")]
    public Task Test(PlatformPackageFeed feed, ActionContext<PlatformPackageFeed> context, PackageFeedService feeds, CancellationToken cancellationToken)
        => PackageFeedActions.TestAsync(feed, context, feeds, cancellationToken);

    [PageAction("Remove credentials", Icon = Icon.KeyRound, Enabled = nameof(HasCredentials), Destructive = true, Confirm = "The saved password or token is deleted. The feed is then called without credentials.")]
    public Task RemoveCredentials(PlatformPackageFeed feed, ActionContext<PlatformPackageFeed> context, PackageFeedService feeds, IAdminCenterAccess access, CancellationToken cancellationToken)
        => PackageFeedActions.RemoveCredentialsAsync(feed, context, feeds, access, cancellationToken);

    public bool HasCredentials(PlatformPackageFeed feed) => feed.HasPassword;
}

internal static class PackageFeedActions
{
    public static async Task AddNuGetOrgAsync(ActionContext context, PackageFeedService feeds, IAdminCenterAccess access, CancellationToken cancellationToken)
    {
        access.Scope(context.User).RequireStaff();
        if ((await feeds.ListAsync(cancellationToken)).Any(f => string.Equals(f.Url, PackageFeedService.NuGetOrgUrl, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(f.CustomerCode)))
            throw new PlatformException(T("nuget.org is already in the list."));
        await feeds.SaveAsync(new PackageFeedInput(PackageFeedService.NuGetOrgName, PackageFeedService.NuGetOrgUrl, null, true, null, null,
            "tags:" + PackageFeedService.ExtensionTag, false), insert: true, cancellationToken);
        context.Message(T("nuget.org added. Every environment now sees its extensions in Extension gallery."));
    }

    public static async Task TestAsync(PlatformPackageFeed feed, ActionContext context, PackageFeedService feeds, CancellationToken cancellationToken)
    {
        try
        {
            var endpoints = await feeds.TestAsync(feed.Name, cancellationToken);
            context.Message(endpoints.Search is null
                ? T("{0} answers, but it has no search service: its extensions cannot be listed.", feed.Name)
                : T("{0} answers and accepts the credentials.", feed.Name));
        }
        catch (PackageFeedException ex)
        {
            throw new PlatformException(ex.Message);
        }
    }

    public static async Task RemoveCredentialsAsync(PlatformPackageFeed feed, ActionContext context, PackageFeedService feeds, IAdminCenterAccess access, CancellationToken cancellationToken)
    {
        PlatformPackageFeedSource.RequireWrite(access.Scope(context.User), feed.CustomerCode);
        await feeds.SaveAsync(new PackageFeedInput(feed.Name, feed.Url, feed.CustomerCode, feed.Enabled, null, string.Empty, feed.SearchQuery, feed.IncludePrerelease), insert: false, cancellationToken);
        context.Message(T("Credentials removed."));
    }
}

/// <summary>
/// The control plane's package feeds. Platform staff manage all of them; an owner sees the shared ones and creates,
/// changes and deletes those of their organizations (an owner's feed always has an organization).
/// </summary>
public sealed class PlatformPackageFeedSource(PackageFeedService feeds, IAdminCenterAccess access, ICurrentUser user) : TableSource<PlatformPackageFeed>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override bool CanAccess(ICurrentUser user) => PlatformErrors.Allowed(access, user);

    private AdminCenterScope Scope => access.Scope(user);

    public override async Task<IReadOnlyList<PlatformPackageFeed>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var scope = Scope;
        return [.. (await feeds.ListAsync(cancellationToken)).Where(f => string.IsNullOrEmpty(f.CustomerCode) || scope.Covers(f.CustomerCode)).Select(Row)];
    }

    public override Task<PlatformPackageFeed> InsertAsync(PlatformPackageFeed row, CancellationToken cancellationToken) => SaveAsync(row, insert: true, cancellationToken);

    public override async Task<PlatformPackageFeed> ModifyAsync(PlatformPackageFeed row, CancellationToken cancellationToken)
    {
        // The caller must also be allowed to manage the feed as it is now, so an owner cannot take over a shared feed
        // by setting its organization.
        var current = (await feeds.ListAsync(cancellationToken)).FirstOrDefault(f => f.Name == row.Name)
            ?? throw new PlatformException(T("The package feed '{0}' does not exist.", row.Name));
        RequireWrite(Scope, current.CustomerCode);
        return await SaveAsync(row, insert: false, cancellationToken);
    }

    public override async Task DeleteAsync(PlatformPackageFeed row, CancellationToken cancellationToken)
    {
        var current = (await feeds.ListAsync(cancellationToken)).FirstOrDefault(f => f.Name == row.Name);
        if (current is null) return;
        RequireWrite(Scope, current.CustomerCode);
        await feeds.DeleteAsync(row.Name, cancellationToken);
    }

    private async Task<PlatformPackageFeed> SaveAsync(PlatformPackageFeed row, bool insert, CancellationToken cancellationToken)
    {
        var customer = string.IsNullOrWhiteSpace(row.CustomerCode) ? null : EnvironmentProvisioner.NormalizeCustomerCode(row.CustomerCode);
        RequireWrite(Scope, customer);
        try
        {
            return Row(await feeds.SaveAsync(new PackageFeedInput(row.Name, row.Url, customer, row.Enabled, row.UserName,
                string.IsNullOrEmpty(row.Password) ? null : row.Password, row.SearchQuery, row.IncludePrerelease), insert, cancellationToken));
        }
        catch (PackageFeedException ex)
        {
            throw new PlatformException(ex.Message);
        }
    }

    /// <summary>A shared feed (no organization) belongs to platform staff; an organization's feed, to whoever manages that organization.</summary>
    internal static void RequireWrite(AdminCenterScope scope, string? customerCode)
    {
        if (string.IsNullOrEmpty(customerCode))
            scope.RequireStaff();
        else
            scope.Require(customerCode);
    }

    private static PlatformPackageFeed Row(PackageFeed feed) => new()
    {
        Name = feed.Name, Url = feed.Url, CustomerCode = feed.CustomerCode, Enabled = feed.Enabled, UserName = feed.UserName, Password = null,
        HasPassword = !string.IsNullOrEmpty(feed.ProtectedSecret), SearchQuery = feed.SearchQuery, IncludePrerelease = feed.IncludePrerelease,
        SystemCreatedAt = feed.SystemCreatedAt, SystemModifiedAt = feed.SystemModifiedAt,
    };
}
