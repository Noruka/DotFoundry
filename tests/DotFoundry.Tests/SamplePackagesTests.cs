using System.Reflection;
using Acme.Customers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// The Northwind sample extensions installed as packages (the <c>.nupkg</c> from <c>dotnet pack</c>), which is the only
/// way to have them in the host. Their assemblies are already in this test process's default context, which references
/// them: the package must still load from its own content.
/// </summary>
public class SamplePackagesTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    /// <summary>In dependency order: the helpdesk and subscriptions depend on the CRM.</summary>
    private static readonly Assembly[] Samples =
    [
        typeof(Northwind.Crm.Account).Assembly,
        typeof(Northwind.Helpdesk.Ticket).Assembly,
        typeof(Northwind.Projects.Project).Assembly,
        typeof(Northwind.Bookings.Booking).Assembly,
        typeof(Northwind.Subscriptions.Subscription).Assembly,
    ];

    /// <summary>A sample's package with the same assembly <c>dotnet pack</c> puts in <c>lib/net10.0</c>.</summary>
    private static (string Id, byte[] Package) PackageOf(Assembly sample)
    {
        var id = sample.GetCustomAttribute<DotFoundry.Extensions.ExtensionAttribute>()!.Id;
        return (id, TestPackages.Build(id, sample.GetName().Version!.ToString(3), (sample.GetName().Name!, File.ReadAllBytes(sample.Location))));
    }

    [Fact]
    public void A_sample_package_validates_although_the_host_has_its_assembly_loaded()
    {
        var validator = new ExtensionValidator();
        var system = typeof(ExtensionCatalog).Assembly;
        var (_, helpdesk) = PackageOf(Samples[1]);

        // The CRM compiled with the host: the packaged helpdesk binds to it.
        var result = validator.Validate(helpdesk, [system, Samples[0]]);
        Assert.True(result.IsValid, result.Report);
        Assert.Contains(result.Messages, m => m == "OK  Dependency 'northwind.crm' >= 1.0.0 is installed (1.0.0).");

        // Without the CRM, the report says the dependency is missing, not that the package has no extension.
        var missing = validator.Validate(helpdesk, [system]);
        Assert.False(missing.IsValid);
        Assert.Contains(missing.Messages, m => m == "ERR Dependency 'northwind.crm' is not installed.");

        // An extension compiled with the host cannot also be installed as a package.
        var builtIn = validator.Validate(helpdesk, [system, Samples[0], Samples[1]], builtIn: ["northwind.crm", "northwind.helpdesk"]);
        Assert.False(builtIn.IsValid);
        Assert.Contains(builtIn.Messages, m => m.StartsWith("ERR The extension 'northwind.helpdesk' is compiled into the host"));
    }

    [Fact]
    public async Task The_five_sample_packages_install_in_a_host_without_the_samples()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 10, 17, 9, 0, 0, TimeSpan.Zero));
        await using var provider = PlatformServices.Build(pg, clock, typeof(Customer).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        var environment = registry.Default;
        await using var session = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var service = session.ServiceProvider.GetRequiredService<ExtensionPackageService>();
        var job = session.ServiceProvider.GetRequiredService<ExtensionValidationJob>();
        var models = session.ServiceProvider.GetRequiredService<IMetadataModelProvider>();

        foreach (var sample in Samples)
        {
            var (id, content) = PackageOf(sample);
            var package = await service.UploadAsync($"{id}.1.0.0.nupkg", new MemoryStream(content));
            await job.ValidateAsync(environment.Name, package.SystemId, CancellationToken.None);
            var validated = Assert.Single(await service.ListAsync(), p => p.SystemId == package.SystemId);
            Assert.True(validated.Status == PackageStatus.Valid, validated.Report);

            await service.InstallAsync(package.SystemId);
            Assert.Equal(PackageStatus.Installed, Assert.Single(await service.ListAsync(), p => p.SystemId == package.SystemId).Status);
            var extension = Assert.Single(models.Current.Extensions, e => e.Id == id);
            // It is the package's copy, not the assembly the process had already loaded.
            Assert.NotSame(sample, extension.Assembly);
        }

        // The helpdesk's table extension on the packaged CRM account.
        var account = models.Current.Tables.Single(t => t.Name == "account" && t.Extension.Id == "northwind.crm");
        Assert.NotNull(account.Field("AccountSupport.SupportAgent"));
    }
}
