namespace DotFoundry.Runtime.Extensions.Symbols;

/// <summary>Settings of the environments' symbol feed (<c>DotFoundry:SymbolFeed</c>).</summary>
public sealed class SymbolFeedOptions
{
    public const string Section = "DotFoundry:SymbolFeed";

    /// <summary>Whether environments publish their feed at <c>/{tenant}/{environment}/_feed</c>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// NuGet flat container (<c>PackageBaseAddress</c>) the platform packages (<see cref="SymbolFeed.PlatformPackages"/>)
    /// are downloaded from at this instance's version: the feed redirects there instead of storing them.
    /// </summary>
    public string PlatformPackagesAddress { get; set; } = "https://api.nuget.org/v3-flatcontainer/";
}
