using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Globalization;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// What keeps a package inside its environment besides the database role: it cannot pass for the platform or for a
/// library the host provides, the control plane never takes packages, and its translations stay in its environment.
/// </summary>
public class EnvironmentBoundaryTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static byte[] Extension(string id, string assemblyName) => DynamicAssembly.CompileBytes(id, $$"""
        [assembly: System.Reflection.AssemblyVersion("1.0.0")]
        namespace {{assemblyName}};
        [Table("bnd_item"), Caption("Item")]
        public class Item : TableEntity { [Key, MaxLength(10)] [Field("code")] public string Code { get; set; } = ""; }
        """, assemblyName);

    [Theory]
    [InlineData("Npgsql")]
    [InlineData("Microsoft.EntityFrameworkCore")]
    [InlineData("System.Net.Http.Extra")]
    [InlineData("DotFoundry.Runtime")]
    public void A_package_cannot_bundle_an_assembly_with_a_reserved_name(string bundled)
    {
        _ = typeof(Npgsql.NpgsqlConnection).Assembly;
        var fake = DynamicAssembly.CompileBytes("bnd.fake", "public static class Fake { public static int Value => 1; }", bundled, withExtensionAttribute: false);
        var package = TestPackages.Build("bnd.fake", "1.0.0", ("BndFake", Extension("bnd.fake", "BndFake")), (bundled, fake));

        var result = new ExtensionValidator().Validate(package, []);

        Assert.False(result.IsValid);
        Assert.Contains(ExtensionSecurityErrors.ForbiddenApi, result.Report);
        Assert.Contains("name reserved", result.Report);
        Assert.Contains(bundled, result.Report);
    }

    [Fact]
    public void A_package_cannot_use_the_platform_extension_id_prefix()
    {
        var package = TestPackages.Build("dotfoundry.admin", "1.0.0", ("BndAdmin", Extension("dotfoundry.admin", "BndAdmin")));

        var result = new ExtensionValidator().Validate(package, []);

        Assert.False(result.IsValid);
        Assert.Contains("reserved", result.Report);
        Assert.Contains(ExtensionSecurityErrors.ForbiddenApi, result.Report);
        Assert.True(ExtensionLoadContext.IsReservedId("DotFoundry.Anything"));
        Assert.False(ExtensionLoadContext.IsReservedId("dotfoundryish"));
    }

    [Fact]
    public async Task The_control_plane_takes_no_packages()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow));
        var registry = await PlatformServices.StartAsync(provider);
        await using var control = PlatformServices.Session(provider, registry.ControlPlane, company: null);
        var service = control.ServiceProvider.GetRequiredService<ExtensionPackageService>();
        var package = TestPackages.Build("bnd.small", "1.0.0", ("BndSmall", Extension("bnd.small", "BndSmall")));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.UploadAsync("bnd.small.nupkg", new MemoryStream(package)));
        Assert.Contains(ExtensionSecurityErrors.ControlPlanePackage, error.Message);
        Assert.Empty(await service.ListAsync());

        // An environment still takes it.
        await using var environment = PlatformServices.Session(provider, registry.Default, PostgresFixture.Company);
        Assert.NotNull(await environment.ServiceProvider.GetRequiredService<ExtensionPackageService>()
            .UploadAsync("bnd.small.nupkg", new MemoryStream(package)));
    }

    [Fact]
    public void Translations_of_a_package_stay_in_its_environment()
    {
        var first = LoadCollectible("BndTrA", """{ "Boundary greeting": "Hola desde A" }""");
        var second = LoadCollectible("BndTrB", null);
        var neighbour = LoadCollectible("BndTrC", null);
        Translations.Scope(first, "bnd-env-a");
        Translations.Scope(second, "bnd-env-b");
        Translations.Scope(neighbour, "bnd-env-a");
        Translations.Load(first);

        using var _ = Translations.Use(CultureInfo.GetCultureInfo("es"));
        Assert.Equal("Hola desde A", Translations.Of(first, "Boundary greeting"));
        Assert.Equal("Hola desde A", Translations.Of(neighbour, "Boundary greeting"));
        Assert.Equal("Boundary greeting", Translations.Of(second, "Boundary greeting"));
        Assert.Equal("Boundary greeting", Translations.Of("Boundary greeting"));
    }

    private static Assembly LoadCollectible(string name, string? spanish)
    {
        var compilation = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText($"namespace {name}; public static class Marker {{ }}")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var resources = spanish is null
            ? []
            : new[] { new ResourceDescription($"Translations/{name}.es.json", () => new MemoryStream(Encoding.UTF8.GetBytes(spanish)), isPublic: true) };
        using var image = new MemoryStream();
        var result = compilation.Emit(image, manifestResources: resources);
        Assert.True(result.Success);
        image.Position = 0;
        return new AssemblyLoadContext(name, isCollectible: true).LoadFromStream(image);
    }
}
