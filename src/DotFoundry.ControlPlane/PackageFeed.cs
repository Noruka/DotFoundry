using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>
/// A NuGet package feed extensions are installed from: nuget.org or a private feed with credentials
/// (Azure DevOps Artifacts, GitHub Packages…). It belongs to the platform: without an organization every environment
/// sees it; with one, only that organization's environments. The password or token is stored encrypted with Data
/// Protection and is never returned to the UI.
/// </summary>
[Table("package_feed", DataPerCompany = false), Caption("Package Feed")]
public class PackageFeed : TableEntity
{
    /// <summary>Unique name in the platform (<c>nuget.org</c>, <c>dynasoft</c>): it is the source stored on every package installed from it.</summary>
    [Key, MaxLength(50), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>The NuGet v3 service index (<c>…/v3/index.json</c>).</summary>
    [MaxLength(500), Field("url"), Caption("Address")]
    public string Url { get; set; } = string.Empty;

    /// <summary>The organization that uses it; empty means all.</summary>
    [MaxLength(40), Field("customer_code"), Caption("Organization")]
    public string? CustomerCode { get; set; }

    [Field("enabled"), Caption("Enabled")]
    public bool Enabled { get; set; } = true;

    /// <summary>Basic authentication user name; with an Azure DevOps token any non-empty value works.</summary>
    [MaxLength(200), Field("user_name"), Caption("User name")]
    public string? UserName { get; set; }

    /// <summary>The password or token, encrypted (Data Protection). Empty means the feed is public.</summary>
    [Field("protected_secret"), Caption("Secret")]
    public string? ProtectedSecret { get; set; }

    /// <summary>
    /// Search query used to list extensions in the feed (NuGet search syntax: <c>tags:dotfoundry-extension</c>).
    /// Empty means every package in the feed (typical for a private feed). Only packages that depend on DotFoundry.Sdk are offered.
    /// </summary>
    [MaxLength(200), Field("search_query"), Caption("Search")]
    public string? SearchQuery { get; set; }

    [Field("include_prerelease"), Caption("Include prerelease")]
    public bool IncludePrerelease { get; set; }

    public override void OnInsert()
    {
        TestField(Name, nameof(Name));
        TestField(Url, nameof(Url));
    }
}
