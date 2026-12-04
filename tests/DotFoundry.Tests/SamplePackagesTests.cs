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
/// Las extensiones de ejemplo Northwind instaladas como paquete (el <c>.nupkg</c> de <c>dotnet pack</c>), que es la única
/// forma de tenerlas en el host desde el 25/11/2026. Sus ensamblados ya están en el contexto por defecto de este proceso
/// de pruebas, que las referencia: el paquete tiene que cargarse igualmente desde su contenido.
/// </summary>
public class SamplePackagesTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    /// <summary>En orden de dependencias: el helpdesk y las suscripciones dependen del CRM.</summary>
    private static readonly Assembly[] Samples =
    [
        typeof(Northwind.Crm.Account).Assembly,
        typeof(Northwind.Helpdesk.Ticket).Assembly,
        typeof(Northwind.Projects.Project).Assembly,
        typeof(Northwind.Bookings.Booking).Assembly,
        typeof(Northwind.Subscriptions.Subscription).Assembly,
    ];

    /// <summary>El paquete de una muestra con el mismo ensamblado que deja <c>dotnet pack</c> en <c>lib/net10.0</c>.</summary>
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

        // El CRM compilado con el host: el helpdesk del paquete se enlaza con él.
        var result = validator.Validate(helpdesk, [system, Samples[0]]);
        Assert.True(result.IsValid, result.Report);
        Assert.Contains(result.Messages, m => m == "OK  Dependency 'northwind.crm' >= 1.0.0 is installed (1.0.0).");

        // Sin el CRM, el informe dice que falta la dependencia, no que el paquete no tenga extensión.
        var missing = validator.Validate(helpdesk, [system]);
        Assert.False(missing.IsValid);
        Assert.Contains(missing.Messages, m => m == "ERR Dependency 'northwind.crm' is not installed.");

        // Una extensión compilada con el host no se puede instalar además como paquete.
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
            // Es la copia del paquete, no el ensamblado que el proceso ya tenía cargado.
            Assert.NotSame(sample, extension.Assembly);
        }

        // La extensión de tabla del helpdesk sobre la cuenta del CRM del paquete.
        var account = models.Current.Tables.Single(t => t.Name == "account" && t.Extension.Id == "northwind.crm");
        Assert.NotNull(account.Field("AccountSupport.SupportAgent"));
    }
}
