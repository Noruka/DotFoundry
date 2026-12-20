using Acme.Customers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>.nupkg packages: reading, validation, runtime installation and startup with what is installed.</summary>
public class ExtensionPackagesTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public void Reader_reads_the_manifest_and_the_assemblies_of_the_target_framework()
    {
        var contents = ExtensionPackageReader.Read(TestPackages.Vehicles("2.1.0"));
        Assert.Equal("fabrikam.vehicles", contents.Manifest.Id);
        Assert.Equal("2.1.0", contents.Manifest.Version);
        Assert.Equal(["Fabrikam.Vehicles.Pkg"], contents.Assemblies.Keys);

        Assert.Throws<PackageFormatException>(() => ExtensionPackageReader.Read([1, 2, 3]));
        Assert.Throws<PackageFormatException>(() => ExtensionPackageReader.Read(TestPackages.Build("x", "1.0.0")));
    }

    [Fact]
    public void Validator_accepts_a_good_package_and_explains_a_bad_one()
    {
        var validator = new ExtensionValidator();
        var installed = new[] { typeof(ExtensionCatalog).Assembly, typeof(Customer).Assembly };

        var good = validator.Validate(TestPackages.Vehicles(), installed);
        Assert.True(good.IsValid, good.Report);
        Assert.Equal("fabrikam.vehicles", good.ExtensionId);
        Assert.Contains(good.Messages, m => m.Contains("1 table(s), 1 page(s)"));

        // The package id does not match the extension's.
        var renamed = validator.Validate(TestPackages.Build("other.id", "1.0.0", ("Fabrikam.Vehicles.Pkg", ExtensionPackageReader.Read(TestPackages.Vehicles()).Assemblies["Fabrikam.Vehicles.Pkg"])), installed);
        Assert.False(renamed.IsValid);
        Assert.Contains(renamed.Messages, m => m.StartsWith("ERR The package id"));

        // No [assembly: Extension].
        var bare = validator.Validate(TestPackages.Build("bare", "1.0.0", ("Bare", DynamicAssembly.CompileBytes("bare", "public class Nothing { }", "Bare", withExtensionAttribute: false))), installed);
        Assert.False(bare.IsValid);
        Assert.Contains(bare.Messages, m => m.Contains("No assembly in the package declares"));

        // A field with a misspelled name: a metadata error with its code.
        var badField = validator.Validate(TestPackages.Vehicles(extra: "[Field(\"BadName\")] public int Doors { get; set; }"), installed);
        Assert.False(badField.IsValid);
        Assert.Contains(badField.Messages, m => m.StartsWith("ERR DF"));

        // Depends on an extension that is not there.
        var dependent = validator.Validate(TestPackages.Build("dep.ext", "1.0.0", ("Dep.Ext", DynamicAssembly.CompileBytes("dep.ext", "", "Dep.Ext", withExtensionAttribute: false)
            .Length > 0 ? DynamicAssemblyWithDependency() : [])), installed);
        Assert.False(dependent.IsValid);
        Assert.Contains(dependent.Messages, m => m.Contains("Dependency 'missing.ext' is not installed"));
    }

    [Fact]
    public void A_package_built_for_a_newer_platform_is_invalid_with_the_missing_type()
    {
        // Like an extension compiled against a newer SDK (with [Unique]) on a host that lacks it: the extension uses a
        // type missing from the assembly it finds. Here the assembly is "Shim": compiled against one with NewAttribute
        // and packaged with another without it.
        var newer = DynamicAssembly.CompileBytes("shim", "namespace Shim { public sealed class NewAttribute : Attribute { } }", "Shim", withExtensionAttribute: false);
        var older = DynamicAssembly.CompileBytes("shim", "namespace Shim { public sealed class OldAttribute : Attribute { } }", "Shim", withExtensionAttribute: false);
        var extension = DynamicAssembly.CompileBytes("future.ext", """
            [Table("gadget")] public class Gadget : TableEntity
            {
                [Key, MaxLength(10), Field("no"), Shim.New] public string No { get; set; } = "";
            }
            """, "Future.Ext", references: [newer]);

        var result = new ExtensionValidator().Validate(TestPackages.Build("future.ext", "1.0.0", ("Future.Ext", extension), ("Shim", older)), [typeof(ExtensionCatalog).Assembly]);
        Assert.False(result.IsValid, result.Report);
        Assert.Contains(result.Messages, m => m.StartsWith("ERR The extension uses the type 'Shim.NewAttribute'") && m.Contains("newer DotFoundry"));
    }

    private static byte[] DynamicAssemblyWithDependency() => DynamicAssembly.CompileBytes("dep.ext",
        "[assembly: Extension(\"dep.ext\", Dependencies = new[] { \"missing.ext\" })]", "Dep.Ext", withExtensionAttribute: false);

    [Fact]
    public async Task Upload_validate_install_and_reload_on_startup()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 10, 10, 9, 0, 0, TimeSpan.Zero));
        await using var provider = PlatformServices.Build(pg, clock, typeof(Customer).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        var environment = registry.Default;
        Assert.False(environment.IsControlPlane, "startup creates the default production environment");

        // The test session: the default environment and its first company, like a Blazor circuit.
        await using var session = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var service = session.ServiceProvider.GetRequiredService<ExtensionPackageService>();
        var job = session.ServiceProvider.GetRequiredService<ExtensionValidationJob>();
        var catalog = session.ServiceProvider.GetRequiredService<ExtensionCatalog>();
        var models = session.ServiceProvider.GetRequiredService<IMetadataModelProvider>();

        var package = await service.UploadAsync("fabrikam.vehicles.1.0.0.nupkg", new MemoryStream(TestPackages.Vehicles()));
        Assert.Equal(PackageStatus.Uploaded, package.Status);
        Assert.Equal("fabrikam.vehicles", package.ExtensionId);

        await job.ValidateAsync(environment.Name, package.SystemId, CancellationToken.None);
        var validated = Assert.Single(await service.ListAsync(), p => p.SystemId == package.SystemId);
        Assert.Equal(PackageStatus.Valid, validated.Status);
        Assert.Contains("OK  Metadata compiled", validated.Report);

        // A package that fails validation is not installed.
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.InstallAsync(Guid.NewGuid()));

        await service.InstallAsync(package.SystemId);
        var installed = Assert.Single(await service.ListAsync(), p => p.SystemId == package.SystemId);
        Assert.Equal(PackageStatus.Installed, installed.Status);
        Assert.Equal(clock.GetUtcNow(), installed.InstalledAt);
        Assert.Contains(models.Current.Extensions, e => e.Id == "fabrikam.vehicles");
        var table = Assert.Single(models.Current.Tables, t => t.Name == "vehicle");
        Assert.NotNull(models.Current.FindPage("Fabrikam.Vehicles.VehicleList"));
        // The control plane does not see the extension: each environment has its own catalog.
        Assert.DoesNotContain(registry.ControlPlane.Models.Current.Extensions, e => e.Id == "fabrikam.vehicles");

        // The table exists and works with the generic service, without a restart.
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var vehicle = EntityTools.New(table);
        table.Field("Plate").Property.SetValue(vehicle, "1234ABC");
        table.Field("Model").Property.SetValue(vehicle, "Van");
        await tables.SaveAsync(table, vehicle, null);
        Assert.Equal(1, (await tables.ListAsync(table, DotFoundry.Data.Querying.ListQuery.All)).Total);
        Assert.Equal(PostgresFixture.Company, vehicle.CompanyName);
        var telemetry = provider.GetRequiredService<DotFoundry.Testing.TestTelemetry>();
        var installedSignal = Assert.Single(telemetry.WithId("DFT0008"), e => e.ExtensionId == "fabrikam.vehicles");
        Assert.Equal("1.0.0", installedSignal.Dimensions["version"]);

        // A new version replaces the previous one and adds its column.
        var v2 = await service.UploadAsync("fabrikam.vehicles.1.1.0.nupkg", new MemoryStream(TestPackages.Vehicles("1.1.0", "[Field(\"doors\")] public int Doors { get; set; } = 4;")));
        await job.ValidateAsync(environment.Name, v2.SystemId, CancellationToken.None);
        await service.InstallAsync(v2.SystemId);
        var all = await service.ListAsync();
        Assert.Equal(PackageStatus.Uninstalled, all.Single(p => p.SystemId == package.SystemId).Status);
        Assert.Equal(PackageStatus.Installed, all.Single(p => p.SystemId == v2.SystemId).Status);
        Assert.Single(catalog.LoadedPackages);
        Assert.NotNull(models.Current.Tables.Single(t => t.Name == "vehicle").Field("Doors"));
        Assert.Equal(1, (await tables.ListAsync(models.Current.Tables.Single(t => t.Name == "vehicle"), DotFoundry.Data.Querying.ListQuery.All)).Total);
        var updatedSignal = Assert.Single(telemetry.WithId("DFT0009"), e => e.ExtensionId == "fabrikam.vehicles");
        Assert.Equal(("1.1.0", "1.0.0"), (updatedSignal.Dimensions["version"], updatedSignal.Dimensions["previousVersion"]));

        // Uninstalling removes the extension from the model and keeps the data; deleting an installed one is rejected.
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteAsync(v2.SystemId));
        await service.UninstallAsync(v2.SystemId);
        Assert.DoesNotContain(models.Current.Extensions, e => e.Id == "fabrikam.vehicles");
        Assert.Single(telemetry.WithId("DFT0010"), e => e.ExtensionId == "fabrikam.vehicles");
        await service.InstallAsync(v2.SystemId);

        // Another process starts: it loads the environments and what is installed in each from its database.
        await using var restarted = PlatformServices.Build(pg, clock, typeof(Customer).Assembly);
        var restartedRegistry = await PlatformServices.StartAsync(restarted);
        Assert.Contains(restartedRegistry.Find(environment.Name)!.Models.Current.Extensions, e => e.Id == "fabrikam.vehicles");
    }
}
