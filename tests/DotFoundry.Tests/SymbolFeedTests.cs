using System.IO.Compression;
using System.Net;
using System.Text;
using Acme.Customers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Cli;
using DotFoundry.Data;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Extensions.Symbols;
using DotFoundry.Security.Services;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Symbols of extension packages and an environment's symbol feed: which assemblies can be debugged, the validation
/// warning, what the feed serves, the Basic credentials of an API client and <c>dotnet dotfoundry symbols</c>.
/// </summary>
public class SymbolFeedTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public void Embedded_symbols_count_and_a_foreign_pdb_is_ignored()
    {
        // The fixtures are built with <DebugType>embedded</DebugType>, like the template.
        var acme = File.ReadAllBytes(typeof(Customer).Assembly.Location);
        Assert.True(PackageSymbols.HasEmbeddedPdb(acme));
        Assert.Empty(ExtensionPackageReader.Read(TestPackages.Build("acme.customers", "1.0.0", ("Acme.Customers", acme))).WithoutSymbols);

        var bare = ExtensionPackageReader.Read(TestPackages.Vehicles());
        Assert.Equal(["Fabrikam.Vehicles.Pkg"], bare.WithoutSymbols);

        // A .pdb next to the assembly that was not built with it is not loaded: it would show the wrong lines.
        var withForeignPdb = ExtensionPackageReader.Read(WithFile(TestPackages.Vehicles(), "lib/net10.0/Fabrikam.Vehicles.Pkg.pdb", [1, 2, 3, 4]));
        Assert.Empty(withForeignPdb.Symbols);
        Assert.Equal(["Fabrikam.Vehicles.Pkg"], withForeignPdb.WithoutSymbols);
    }

    [Fact]
    public void Validation_warns_about_a_package_without_symbols_but_accepts_it()
    {
        var installed = new[] { typeof(ExtensionCatalog).Assembly, typeof(Customer).Assembly };
        var result = new ExtensionValidator().Validate(TestPackages.Vehicles(), installed);
        Assert.True(result.IsValid, result.Report);
        Assert.Contains(result.Messages, m => m.StartsWith("WARN No symbols (PDB) for Fabrikam.Vehicles.Pkg") && m.Contains(SymbolFeedErrors.MissingSymbols));
    }

    [Fact]
    public async Task The_feed_serves_installed_packages_and_points_platform_packages_to_nuget_org()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        await using var provider = PlatformServices.Build(pg, clock, typeof(Customer).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        await using var session = PlatformServices.Session(provider, registry.Default, PostgresFixture.Company);
        var packages = session.ServiceProvider.GetRequiredService<ExtensionPackageService>();
        var content = TestPackages.Vehicles("1.2.0");
        var package = await packages.UploadAsync("fabrikam.vehicles.1.2.0.nupkg", new MemoryStream(content));
        await session.ServiceProvider.GetRequiredService<ExtensionValidationJob>().ValidateAsync(registry.Default.Name, package.SystemId, CancellationToken.None);
        await packages.InstallAsync(package.SystemId);

        var feed = new SymbolFeed(session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), new SymbolFeedOptions());
        var listed = await feed.ListAsync();
        var vehicles = Assert.Single(listed, p => p.Id == "fabrikam.vehicles");
        Assert.Equal(("1.2.0", SymbolPackageKind.Extension, false), (vehicles.Version, vehicles.Kind, vehicles.HasSymbols));
        var sdk = Assert.Single(listed, p => p.Id == "DotFoundry.Sdk");
        Assert.Equal((SymbolPackageKind.Platform, SymbolFeed.PlatformVersion), (sdk.Kind, sdk.Version));
        Assert.Contains(listed, p => p.Id == "DotFoundry.Testing");

        Assert.Equal(["1.2.0"], await feed.VersionsAsync("Fabrikam.Vehicles"));
        Assert.Equal(content, await feed.ContentAsync("FABRIKAM.VEHICLES", "1.2.0.0"));
        Assert.Null(await feed.ContentAsync("fabrikam.vehicles", "1.1.0"));

        var version = SymbolFeed.Normalize(SymbolFeed.PlatformVersion);
        Assert.Equal($"https://api.nuget.org/v3-flatcontainer/dotfoundry.sdk/{version}/dotfoundry.sdk.{version}.nupkg", feed.PlatformPackageAddress("dotfoundry.sdk", SymbolFeed.PlatformVersion)?.ToString());
        // Only this instance's version: the feed promises exactly what runs here.
        Assert.Null(feed.PlatformPackageAddress("DotFoundry.Sdk", "0.0.1"));
        Assert.Null(feed.PlatformPackageAddress("DotFoundry.Runtime", SymbolFeed.PlatformVersion));
    }

    [Fact]
    public void Basic_credentials_are_a_client_id_and_a_secret()
    {
        Assert.Equal(("client-1", "s3:cret"), ClientBasicAuthenticationHandler.Parse(Convert.ToBase64String(Encoding.UTF8.GetBytes("client-1:s3:cret"))));
        Assert.Null(ClientBasicAuthenticationHandler.Parse(Convert.ToBase64String(Encoding.UTF8.GetBytes("no-secret:"))));
        Assert.Null(ClientBasicAuthenticationHandler.Parse(Convert.ToBase64String(Encoding.UTF8.GetBytes(":secret"))));
        Assert.Null(ClientBasicAuthenticationHandler.Parse("not base64!"));
    }

    [Fact]
    public async Task Symbols_command_adds_the_feed_to_nuget_config_without_the_secret()
    {
        var folder = Directory.CreateTempSubdirectory("dotfoundry-symbols-").FullName;
        File.WriteAllText(Path.Combine(folder, "Contoso.Sales.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="DotFoundry.Sdk" Version="0.0.9" /></ItemGroup></Project>
            """);
        var handler = new ManifestHandler();
        var output = new StringWriter();
        var error = new StringWriter();
        var variables = new Dictionary<string, string?> { [SymbolsCommand.SecretVariable] = "top-secret" };

        var exit = await SymbolsCommand.RunAsync(["https://erp.example.com/contoso/production", "--client-id", "dev-client", "--project", folder], output, error, name => variables.GetValueOrDefault(name), handler);

        Assert.Equal(0, exit);
        Assert.Equal("https://erp.example.com/contoso/production/_feed/manifest.json", handler.Requested?.ToString());
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("dev-client:top-secret")), handler.Authorization);
        Assert.Contains("contoso.sales", output.ToString());
        Assert.Contains("DotFoundry.Sdk 0.0.9", error.ToString());
        var config = File.ReadAllText(Path.Combine(folder, "nuget.config"));
        Assert.Contains("https://api.nuget.org/v3/index.json", config);
        Assert.Contains("key=\"dotfoundry-contoso-production\" value=\"https://erp.example.com/contoso/production/_feed/v3/index.json\"", config);
        Assert.Contains("%DOTFOUNDRY_CLIENT_SECRET%", config);
        Assert.DoesNotContain("top-secret", config);

        // Running it again replaces the source instead of adding a second one.
        await SymbolsCommand.RunAsync(["https://erp.example.com/contoso/production", "--client-id", "dev-client", "--project", folder], output, error, name => variables.GetValueOrDefault(name), handler);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Path.Combine(folder, "nuget.config")), "key=\"dotfoundry-contoso-production\""));

        await Assert.ThrowsAsync<CliException>(() => SymbolsCommand.RunAsync(["https://erp.example.com/contoso"], output, error, _ => "x", handler));
        await Assert.ThrowsAsync<CliException>(() => SymbolsCommand.RunAsync(["https://erp.example.com/contoso/production", "--project", folder], output, error, _ => null, handler));
        handler.Status = HttpStatusCode.Unauthorized;
        var rejected = await Assert.ThrowsAsync<CliException>(() => SymbolsCommand.RunAsync(["https://erp.example.com/contoso/production", "--client-id", "dev-client", "--project", folder], output, error, name => variables.GetValueOrDefault(name), handler));
        Assert.Equal(CliErrors.SymbolsFailed, rejected.Code);
    }

    private sealed class ManifestHandler : HttpMessageHandler
    {
        public Uri? Requested { get; private set; }
        public string? Authorization { get; private set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requested = request.RequestUri;
            Authorization = request.Headers.Authorization?.ToString();
            return Task.FromResult(new HttpResponseMessage(Status)
            {
                Content = new StringContent("""
                    {"environment":"contoso/production","platformVersion":"0.1.1","feed":"https://erp.example.com/contoso/production/_feed/v3/index.json",
                     "packages":[{"id":"contoso.sales","version":"1.0.0","kind":"Extension","name":"Sales","hasSymbols":true},
                                 {"id":"DotFoundry.Sdk","version":"0.1.1","kind":"Platform","name":"DotFoundry.Sdk","hasSymbols":true}]}
                    """, Encoding.UTF8, "application/json"),
            });
        }
    }

    private static byte[] WithFile(byte[] package, string path, byte[] content)
    {
        using var buffer = new MemoryStream();
        buffer.Write(package);
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Update, leaveOpen: true))
        using (var entry = zip.CreateEntry(path).Open())
            entry.Write(content);
        return buffer.ToArray();
    }
}
