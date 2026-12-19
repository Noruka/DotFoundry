using System.ComponentModel.DataAnnotations;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensions.Symbols;
using DotFoundry.Tables;
using Microsoft.Extensions.Configuration;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Platform;

/// <summary>A package of the environment's symbol feed (<see cref="SymbolFeed"/>): a virtual table, read-only.</summary>
[Table("symbol_package", Type = TableType.Virtual), Caption("Symbol Package")]
public class SymbolPackage : TableEntity
{
    [Key, MaxLength(100), Field("package_id"), Caption("Package")]
    public string PackageId { get; set; } = string.Empty;

    [MaxLength(50), Field("version"), Caption("Version")]
    public string Version { get; set; } = string.Empty;

    [Field("kind"), Caption("Kind")]
    public SymbolPackageKind Kind { get; set; }

    [MaxLength(200), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [Field("has_symbols"), Caption("Has symbols")]
    public bool HasSymbols { get; set; }

    /// <summary>False when the extension hides its code: the feed serves only its structure, without method bodies or symbols.</summary>
    [Field("shows_code"), Caption("Shows code")]
    public bool ShowsCode { get; set; }
}

/// <summary>
/// What the environment's symbol feed serves, so developers restore exactly what runs here and debug with the same
/// symbols. Being allowed to open this page is also the permission an API client needs to use the feed.
/// </summary>
[Page(UsageCategory.Administration), Caption("Symbol packages")]
public class SymbolPackageList : ListPage<SymbolPackage>
{
    protected override void Build(ListBuilder<SymbolPackage> list)
    {
        list.Column(p => p.PackageId).Width(260);
        list.Column(p => p.Version).Width(120);
        list.Column(p => p.Kind).Width(130);
        list.Column(p => p.Name);
        list.Column(p => p.HasSymbols).Width(140);
        list.Column(p => p.ShowsCode).Width(140);
        list.OrderBy(p => p.PackageId);
    }

    [PageAction("Feed address", Icon = Icon.Link, Promoted = true,
        Tooltip = "Shows the address of this environment's NuGet feed and how to use it from an extension project.")]
    public Task FeedAddress(ActionContext<SymbolPackage> context, EnvironmentAccessor session, IConfiguration configuration)
    {
        var environment = session.Current;
        var prefix = $"/{environment.CustomerCode}/{environment.Name}";
        // Without a configured public address the page cannot know the instance's: the reader completes it.
        var root = DotFoundry.Runtime.PublicAddress.From(configuration)?.ToString().TrimEnd('/') ?? "https://<instance>";
        context.Message(T("Feed address: {0}. Sign in with an API client allowed to open this page: user name = its client id, password = its secret. In an extension project, run: dotnet dotfoundry symbols {1}",
            root + SymbolFeedEndpoints.IndexPath(environment.CustomerCode, environment.Name), root + prefix));
        return Task.CompletedTask;
    }
}

public sealed class SymbolPackageSource(SymbolFeed feed) : TableSource<SymbolPackage>
{
    public override TableOperations Operations => TableOperations.Read;

    public override async Task<IReadOnlyList<SymbolPackage>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => [.. (await feed.ListAsync(cancellationToken)).Select(p => new SymbolPackage
        {
            PackageId = p.Id,
            Version = p.Version,
            Kind = p.Kind,
            Name = p.Name,
            HasSymbols = p.HasSymbols,
            ShowsCode = p.ShowsCode,
        })];
}
