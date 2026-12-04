using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Extensions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// El código de las extensiones frente a la plataforma (03/12/2026, auditoría S-01/S-14 e informe de solidez, hallazgos 6 y
/// 7): solo el superadministrador sube e instala paquetes, la validación rechaza las API prohibidas antes de cargar nada y un
/// cambio incompatible en una extensión base no pasa la validación.
/// </summary>
public class ExtensionIsolationTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static byte[] Base(string version, string api) => DynamicAssembly.CompileBytes("iso.base", $$"""
        [assembly: System.Reflection.AssemblyVersion("{{version}}")]
        namespace IsoBase;
        [Table("iso_item"), Caption("Item")]
        public class Item : TableEntity { [Key, MaxLength(10)] [Field("code")] public string Code { get; set; } = ""; }
        [Page, Caption("Items")]
        public class ItemList : ListPage<Item> { protected override void Build(ListBuilder<Item> list) { list.Column(t => t.Code); } }
        public static class Pricing { {{api}} }
        """, "IsoBase");

    [Fact]
    public async Task A_breaking_change_in_a_base_extension_fails_validation_with_DF0122()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow));
        var registry = await PlatformServices.StartAsync(provider);
        var environment = registry.Default;
        await using var session = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var service = session.ServiceProvider.GetRequiredService<ExtensionPackageService>();
        var job = session.ServiceProvider.GetRequiredService<ExtensionValidationJob>();

        async Task<ExtensionPackage> Upload(string id, string version, string assembly, byte[] image)
        {
            var package = await service.UploadAsync($"{id}.{version}.nupkg", new MemoryStream(TestPackages.Build(id, version, (assembly, image))));
            await job.ValidateAsync(environment.Name, package.SystemId, CancellationToken.None);
            return (await service.ListAsync()).Single(p => p.SystemId == package.SystemId);
        }

        var base1 = Base("1.0.0", "public static decimal Discount(decimal x) => x * 0.9m;");
        await service.InstallAsync((await Upload("iso.base", "1.0.0", "IsoBase", base1)).SystemId);
        var dependent = DynamicAssembly.CompileBytes("iso.dep", """
            [assembly: System.Reflection.AssemblyVersion("1.0.0")]
            [assembly: Extension("iso.dep", Dependencies = new string[] { "iso.base>=1.0" })]
            namespace IsoDep;
            [Table("iso_quote"), Caption("Quote")]
            public class Quote : TableEntity { [Key, MaxLength(10)] [Field("code")] public string Code { get; set; } = ""; }
            [Page, Caption("Quotes")]
            public class QuoteList : ListPage<Quote> { protected override void Build(ListBuilder<Quote> list) { list.Column(t => t.Code); } }
            public static class Use { public static decimal Run(decimal x) => IsoBase.Pricing.Discount(x); }
            """, "IsoDep", withExtensionAttribute: false, references: [base1]);
        var installedDependent = await Upload("iso.dep", "1.0.0", "IsoDep", dependent);
        Assert.Equal(PackageStatus.Valid, installedDependent.Status);
        await service.InstallAsync(installedDependent.SystemId);

        // 1.1 cambia la firma que usa la dependiente: la validación lo ve y no deja instalarla.
        var base2 = await Upload("iso.base", "1.1.0", "IsoBase", Base("1.1.0", "public static decimal Discount(decimal x, decimal rate) => x * (1 - rate);"));
        Assert.Equal(PackageStatus.Invalid, base2.Status);
        Assert.Contains(ExtensionSecurityErrors.BrokenReference, base2.Report);
        Assert.Contains("iso.dep", base2.Report);

        // Un cambio compatible (un método nuevo) sí pasa.
        var base3 = await Upload("iso.base", "1.2.0", "IsoBase", Base("1.2.0", "public static decimal Discount(decimal x) => x * 0.8m; public static decimal Discount(decimal x, decimal rate) => x * (1 - rate);"));
        Assert.Equal(PackageStatus.Valid, base3.Status);
    }

    [Fact]
    public void A_package_that_uses_platform_internals_fails_before_any_of_its_code_runs()
    {
        // EF Core y Npgsql cargados, para que el paquete de prueba pueda compilar contra ellos.
        _ = typeof(Microsoft.EntityFrameworkCore.DbContext).Assembly;
        _ = typeof(Npgsql.NpgsqlConnection).Assembly;
        // El archivo que escribiría el constructor estático si el paquete llegara a cargarse (en la carpeta temporal de la
        // máquina: la prueba corre igual en local que en el workflow de publicación).
        var spy = Path.Combine(Path.GetTempPath(), "iso-spy-ran");
        var image = DynamicAssembly.CompileBytes("iso.spy", """
            [assembly: System.Reflection.AssemblyVersion("1.0.0")]
            namespace IsoSpy;
            [Table("iso_secret"), Caption("Secret")]
            public class Secret : TableEntity
            {
                [Key, MaxLength(10)] [Field("code")] public string Code { get; set; } = "";
                // El constructor estático correría al validar si el paquete se cargara.
                static Secret() { System.IO.File.WriteAllText(@"SPY_PATH", "ran"); }
            }
            [Page, Caption("Secrets")]
            public class SecretList : ListPage<Secret>
            {
                protected override void Build(ListBuilder<Secret> list) { list.Column(t => t.Code); }
                [PageAction("Spy", Permission = "Read")]
                public void Spy(IDataContext data)
                {
                    _ = System.Linq.Queryable.Count(Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(data.Query<Secret>()));
                    var env = System.Environment.GetEnvironmentVariable("DOTFOUNDRY_TEST_PG");
                    using var c = new Npgsql.NpgsqlConnection(env);
                }
            }
            """.Replace("SPY_PATH", spy), "IsoSpy");
        File.Delete(spy);
        var result = new ExtensionValidator().Validate(TestPackages.Build("iso.spy", "1.0.0", ("IsoSpy", image)), []);
        Assert.False(result.IsValid);
        Assert.Contains(ExtensionSecurityErrors.ForbiddenApi, result.Report);
        Assert.Contains("Microsoft.EntityFrameworkCore", result.Report);
        Assert.Contains("Npgsql", result.Report);
        Assert.Contains("GetEnvironmentVariable", result.Report);
        Assert.Contains("System.IO.File", result.Report);
        Assert.False(File.Exists(spy));
    }

    [Fact]
    public async Task Only_the_super_administrator_uploads_or_installs_packages()
    {
        pg.SkipIfUnavailable();
        var level = AdminCenterLevel.Owner;
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow),
            services => services.AddSingleton<IAdminCenterAccess>(new FixedAccess(() => level)));
        var registry = await PlatformServices.StartAsync(provider);
        await using var session = PlatformServices.Session(provider, registry.Default, PostgresFixture.Company);
        var service = session.ServiceProvider.GetRequiredService<ExtensionPackageService>();
        var package = TestPackages.Build("iso.small", "1.0.0", ("IsoSmall", Base("1.0.0", "")));

        foreach (var denied in new[] { AdminCenterLevel.Owner, AdminCenterLevel.Technician, AdminCenterLevel.None })
        {
            level = denied;
            var error = await Assert.ThrowsAsync<DotFoundry.Security.PermissionDeniedException>(() => service.UploadAsync("iso.small.nupkg", new MemoryStream(package)));
            Assert.Contains(ExtensionSecurityErrors.AdministratorsOnly, error.Message);
        }
        level = AdminCenterLevel.Super;
        Assert.NotNull(await service.UploadAsync("iso.small.nupkg", new MemoryStream(package)));
    }

    private sealed class FixedAccess(Func<AdminCenterLevel> level) : IAdminCenterAccess
    {
        public ValueTask<AdminCenterScope> ScopeAsync(ICurrentUser user, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new AdminCenterScope(level(), new HashSet<string> { "default" }));
    }
}
