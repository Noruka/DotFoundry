using Acme.Customers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using NuGet.Versioning;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Extensions.Gallery;
using DotFoundry.Runtime.Platform;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Extension galleries: NuGet v3 protocol, SDK compatibility, installation and updates.</summary>
public class ExtensionGalleryTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly PlatformSdkVersion Sdk = new(NuGetVersion.Parse("1.2.0"));

    private static NuGetFeedClient Client(FakeNuGetFeed feed) => new(feed, TimeProvider.System);

    [Fact]
    public async Task Client_reads_index_search_versions_and_package()
    {
        var feed = new FakeNuGetFeed().Add("acme.tools", "1.0.0").Add("acme.tools", "1.10.0").Add("acme.tools", "1.9.0").Add("other.lib", "3.0.0", sdkRange: null);
        var client = Client(feed);
        var connection = new FeedConnection(feed.Url);

        var found = await client.SearchAsync(connection, null, prerelease: false, 0, 50);
        Assert.Equal(["acme.tools", "other.lib"], found.Select(f => f.Id));
        Assert.Equal("Tests", found[0].Authors);
        Assert.Equal(42, found[0].TotalDownloads);

        // Newest to oldest, by version and not by text.
        var versions = await client.VersionsAsync(connection, "Acme.Tools");
        Assert.Equal(["1.10.0", "1.9.0", "1.0.0"], versions.Select(v => v.Version.ToNormalizedString()));
        Assert.Equal("DotFoundry.Sdk", Assert.Single(Assert.Single(versions[0].DependencyGroups).Dependencies).Id);
        Assert.Empty(await client.VersionsAsync(connection, "missing.package"));

        // With the registration pages outside the index, they are requested one by one.
        feed.PagedRegistrations = true;
        Assert.Equal(3, (await client.VersionsAsync(connection, "acme.tools")).Count);

        var bytes = await client.DownloadAsync(connection, "Acme.Tools", NuGetVersion.Parse("1.9.0"), ExtensionPackageService.MaxPackageSize);
        Assert.Equal(feed.Packages[2].Content, bytes);
        var missing = await Assert.ThrowsAsync<PackageFeedException>(() => client.DownloadAsync(connection, "acme.tools", NuGetVersion.Parse("9.9.9"), 1024));
        Assert.Equal(PackageFeedErrors.PackageNotFound, missing.Code);
        await Assert.ThrowsAsync<PackageFormatException>(() => client.DownloadAsync(connection, "acme.tools", NuGetVersion.Parse("1.9.0"), 10));
    }

    [Fact]
    public async Task Credentials_go_only_to_the_server_of_the_feed()
    {
        var feed = new FakeNuGetFeed("https://pkgs.dev.azure.com/org/_packaging/feed/nuget") { Password = "secret", DownloadHost = "https://blob.storage.test" }.Add("acme.tools", "1.0.0");
        var client = Client(feed);

        // Without credentials, or with wrong ones, the gallery returns 401 and the error says so.
        var anonymous = await Assert.ThrowsAsync<PackageFeedException>(() => client.EndpointsAsync(new FeedConnection(feed.Url)));
        Assert.Equal(PackageFeedErrors.Unauthorized, anonymous.Code);
        Assert.Contains("asks for credentials", anonymous.Message);
        var wrong = await Assert.ThrowsAsync<PackageFeedException>(() => client.EndpointsAsync(new FeedConnection(feed.Url, "pat", "wrong")));
        Assert.Contains("rejected the credentials", wrong.Message);

        var connection = new FeedConnection(feed.Url, "pat", "secret");
        await client.VersionsAsync(connection, "acme.tools");
        await client.DownloadAsync(connection, "acme.tools", NuGetVersion.Parse("1.0.0"), ExtensionPackageService.MaxPackageSize);
        Assert.All(feed.Requests.Where(r => r.Url.StartsWith("https://pkgs.dev.azure.com")).Skip(2), r => Assert.NotNull(r.Authorization));
        // The download is on another server: the token does not travel there.
        var download = Assert.Single(feed.Requests, r => r.Url.StartsWith("https://blob.storage.test"));
        Assert.Null(download.Authorization);
    }

    [Fact]
    public void A_version_is_compatible_when_its_sdk_range_admits_the_platform()
    {
        static FeedPackageVersion Version(string version, string? range, string framework = "net10.0", bool listed = true, string dependency = "DotFoundry.Sdk")
            => new("acme.tools", NuGetVersion.Parse(version), listed, null, null, null, [new FeedDependencyGroup(framework, [new FeedDependency(dependency, range)])]);

        var versions = ExtensionGalleryService.Interpret([
            Version("3.0.0", "[2.0.0, )"),               // requires a newer SDK
            Version("2.1.0-beta", "[1.0.0, )"),          // preliminar
            Version("2.0.0", "[1.2.0, )"),
            Version("1.9.0", "[1.0.0, )", listed: false), // unlisted from the gallery
            Version("1.5.0", "[1.0.0, 1.1.0]"),          // capped: does not accept 1.2
            Version("1.0.0", "[1.0.0, )", dependency: "Other.Sdk"),
        ]);
        Assert.Equal(5, versions.Count);
        Assert.Equal([false, true, true, false, false], versions.Select(v => v.CompatibleWith(Sdk)));
        Assert.Equal(">= 2.0.0", versions[0].SdkText);
        Assert.False(versions[4].IsExtension);

        var package = new GalleryPackageInfo("feed", "acme.tools", null, null, null, null, null, versions);
        Assert.Equal("2.0.0", package.Best(Sdk, prerelease: false)!.Version.ToNormalizedString());
        Assert.Equal("2.1.0-beta", package.Best(Sdk, prerelease: true)!.Version.ToNormalizedString());

        // Gallery row states based on what is installed.
        GalleryStatus Status(string? installed) => GalleryPackageSource.Row(package, false,
            installed is null ? new Dictionary<string, string>() : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Acme.Tools"] = installed }, Sdk).Status;
        Assert.Equal(GalleryStatus.Available, Status(null));
        Assert.Equal(GalleryStatus.UpdateAvailable, Status("1.5.0"));
        Assert.Equal(GalleryStatus.Installed, Status("2.0.0"));
        var future = new GalleryPackageInfo("feed", "acme.tools", null, null, null, null, null, [versions[0]]);
        var row = GalleryPackageSource.Row(future, false, new Dictionary<string, string>(), Sdk);
        Assert.Equal(GalleryStatus.Incompatible, row.Status);
        Assert.Equal("3.0.0", row.Version);
    }

    [Theory]
    [InlineData("https://api.nuget.org/v3/index.json", null)]
    [InlineData("http://feed.example/v3/index.json", "https")]
    [InlineData("https://user:pat@feed.example/v3/index.json", "user name or password")]
    [InlineData("https://10.0.0.5/v3/index.json", "private")]
    [InlineData("ftp://feed.example/index.json", "absolute https URL")]
    public void Feed_addresses_are_checked(string url, string? problem)
    {
        var found = PackageFeedAddresses.Problem(url, new PackageFeedOptions());
        if (problem is null) Assert.Null(found);
        else Assert.Contains(problem, found);
    }

    [Fact]
    public async Task Feeds_gallery_install_and_updates()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
        var feed = new FakeNuGetFeed { Password = "secret" }
            .Add("fabrikam.vehicles", "1.0.0", "[1.0.0, )", TestPackages.Vehicles("1.0.0"))
            .Add("fabrikam.future", "5.0.0", "[9.0.0, )")
            .Add("Newtonsoft.Json", "13.0.4", sdkRange: null);
        await using var provider = PlatformServices.Build(pg, clock, services =>
        {
            services.AddDotFoundryExtensionGallery(new PackageFeedOptions());
            services.Replace(ServiceDescriptor.Singleton<IHttpClientFactory>(feed));
            services.Replace(ServiceDescriptor.Singleton(Sdk));
            services.Replace(ServiceDescriptor.Singleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider()));
        }, typeof(Customer).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        var environment = registry.Default;
        await using var session = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var feeds = session.ServiceProvider.GetRequiredService<PackageFeedService>();
        var gallery = session.ServiceProvider.GetRequiredService<ExtensionGalleryService>();
        var packages = session.ServiceProvider.GetRequiredService<ExtensionPackageService>();
        var job = session.ServiceProvider.GetRequiredService<ExtensionValidationJob>();
        var models = session.ServiceProvider.GetRequiredService<IMetadataModelProvider>();

        // Invalid data: name, address and organization.
        await Assert.ThrowsAsync<FieldValidationException>(() => feeds.SaveAsync(new PackageFeedInput("x", feed.Url, null, true, null, null, null, false), insert: true));
        await Assert.ThrowsAsync<FieldValidationException>(() => feeds.SaveAsync(new PackageFeedInput("private", "http://feed.test/index.json", null, true, null, null, null, false), insert: true));
        await Assert.ThrowsAsync<FieldValidationException>(() => feeds.SaveAsync(new PackageFeedInput("private", feed.Url, "nobody", true, null, null, null, false), insert: true));

        // The private gallery stores the token encrypted; this environment does not see another organization's gallery.
        var saved = await feeds.SaveAsync(new PackageFeedInput("private", feed.Url, environment.CustomerCode, true, "pat", "secret", null, false), insert: true);
        Assert.NotNull(saved.ProtectedSecret);
        Assert.DoesNotContain("secret", saved.ProtectedSecret);
        Assert.Equal("secret", feeds.Connection(saved).Password);
        await session.ServiceProvider.GetRequiredService<ControlPlaneService>().SaveCustomerAsync("other", "Other", null);
        await feeds.SaveAsync(new PackageFeedInput("theirs", feed.Url, "other", true, null, null, null, false), insert: true);
        Assert.Equal(["private"], (await gallery.FeedsAsync()).Select(f => f.Name));
        var foreign = await Assert.ThrowsAsync<PackageFeedException>(() => gallery.InstallAsync("theirs", "fabrikam.vehicles"));
        Assert.Equal(PackageFeedErrors.FeedNotAvailable, foreign.Code);
        Assert.NotNull((await feeds.TestAsync("private")).Search);

        // Only packages that depend on DotFoundry.Sdk are listed.
        var content = Assert.Single(await gallery.BrowseAsync());
        Assert.Null(content.Error);
        Assert.Equal(["fabrikam.future", "fabrikam.vehicles"], content.Packages.Select(p => p.Id));

        // The page's virtual table: states and versions.
        var tables = session.ServiceProvider.GetRequiredService<DotFoundry.Runtime.TableService>();
        var rows = (await tables.ListAsync(models.Current.Table(typeof(GalleryPackage)), DotFoundry.Data.Querying.ListQuery.All)).Items.Cast<GalleryPackage>().ToList();
        Assert.Equal(GalleryStatus.Incompatible, rows.Single(r => r.PackageId == "fabrikam.future").Status);
        Assert.Equal(GalleryStatus.Available, rows.Single(r => r.PackageId == "fabrikam.vehicles").Status);

        // Anything that is not an extension or requires another SDK is not downloaded.
        Assert.Equal(PackageFeedErrors.IncompatibleSdk, (await Assert.ThrowsAsync<PackageFeedException>(() => gallery.InstallAsync("private", "fabrikam.future"))).Code);
        Assert.Equal(PackageFeedErrors.IncompatibleSdk, (await Assert.ThrowsAsync<PackageFeedException>(() => gallery.InstallAsync("private", "Newtonsoft.Json"))).Code);
        Assert.Equal(PackageFeedErrors.PackageNotFound, (await Assert.ThrowsAsync<PackageFeedException>(() => gallery.InstallAsync("private", "missing.package"))).Code);

        // Install: it is downloaded, stays as uploaded with its source and validation installs it on its own.
        var downloaded = await gallery.InstallAsync("private", "fabrikam.vehicles");
        Assert.Equal(PackageStatus.Uploaded, downloaded.Status);
        Assert.Equal("private", downloaded.Source);
        Assert.True(downloaded.AutoInstall);
        await Assert.ThrowsAsync<InvalidOperationException>(() => gallery.InstallAsync("private", "fabrikam.vehicles"));
        await job.ValidateAsync(environment.Name, downloaded.SystemId, CancellationToken.None);
        var installed = (await packages.ListAsync()).Single(p => p.SystemId == downloaded.SystemId);
        Assert.Equal(PackageStatus.Installed, installed.Status);
        Assert.Contains(models.Current.Extensions, e => e.Id == "fabrikam.vehicles");
        await Assert.ThrowsAsync<InvalidOperationException>(() => gallery.InstallAsync("private", "fabrikam.vehicles"));

        // Up to date: no updates.
        Assert.Empty(await gallery.CheckUpdatesAsync());
        Assert.Equal(clock.GetUtcNow(), (await packages.ListAsync()).Single(p => p.SystemId == downloaded.SystemId).UpdateCheckedAt);

        // A compatible 1.1.0, a 2.0.0 that requires another SDK and a prerelease are published: the update is 1.1.0.
        feed.Add("fabrikam.vehicles", "1.1.0", "[1.0.0, )", TestPackages.Vehicles("1.1.0", "[Field(\"doors\")] public int Doors { get; set; } = 4;"))
            .Add("fabrikam.vehicles", "2.0.0", "[9.0.0, )")
            .Add("fabrikam.vehicles", "1.2.0-beta", "[1.0.0, )");
        Assert.Empty(await gallery.CheckUpdatesAsync());   // what was read stays in memory
        clock.Advance(TimeSpan.FromMinutes(11));
        var update = Assert.Single(await gallery.CheckUpdatesAsync());
        Assert.Equal(new ExtensionUpdate("fabrikam.vehicles", "1.0.0", "1.1.0", "private"), update);
        rows = (await tables.ListAsync(models.Current.Table(typeof(GalleryPackage)), DotFoundry.Data.Querying.ListQuery.All)).Items.Cast<GalleryPackage>().ToList();
        var vehicles = rows.Single(r => r.PackageId == "fabrikam.vehicles");
        Assert.Equal((GalleryStatus.UpdateAvailable, "1.1.0", "1.0.0"), (vehicles.Status, vehicles.Version, vehicles.InstalledVersion));
        var versionRows = (await tables.ListAsync(models.Current.Table(typeof(GalleryPackageVersion)), new DotFoundry.Data.Querying.ListQuery
        {
            Filters = [new("Feed", DotFoundry.Data.Querying.ListOperator.Equals, "private"), new("PackageId", DotFoundry.Data.Querying.ListOperator.Equals, "fabrikam.vehicles")],
        })).Items.Cast<GalleryPackageVersion>().OrderBy(v => v.Rank).ToList();
        Assert.Equal(["2.0.0", "1.2.0-beta", "1.1.0", "1.0.0"], versionRows.Select(v => v.Version));
        Assert.Equal([false, true, true, true], versionRows.Select(v => v.Compatible));
        Assert.True(versionRows[3].Installed);

        // "Update" downloads that version and, once validated, replaces the previous one.
        var newer = await gallery.UpdateAsync(downloaded.SystemId);
        Assert.Equal("1.1.0", newer.Version);
        await job.ValidateAsync(environment.Name, newer.SystemId, CancellationToken.None);
        var all = await packages.ListAsync();
        Assert.Equal(PackageStatus.Uninstalled, all.Single(p => p.SystemId == downloaded.SystemId).Status);
        Assert.Null(all.Single(p => p.SystemId == downloaded.SystemId).AvailableVersion);
        Assert.Equal(PackageStatus.Installed, all.Single(p => p.SystemId == newer.SystemId).Status);
        Assert.NotNull(models.Current.Tables.Single(t => t.Name == "vehicle").Field("Doors"));
        Assert.Empty(await gallery.CheckUpdatesAsync());

        // A gallery that stops accepting the token does not break the list: its content carries the error.
        feed.Password = "rotated";
        var failed = Assert.Single(await gallery.BrowseAsync(refresh: true));
        Assert.Contains(PackageFeedErrors.Unauthorized, failed.Error);

        // Once disabled, the environment no longer sees it.
        await feeds.SaveAsync(new PackageFeedInput("private", feed.Url, environment.CustomerCode, false, "pat", null, null, false), insert: false);
        Assert.Empty(await gallery.FeedsAsync());
        Assert.NotNull((await feeds.ListAsync()).Single(f => f.Name == "private").ProtectedSecret);
    }
}
