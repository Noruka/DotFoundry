using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Punto 5.1 del repaso: dependencias con versión mínima, sin bajadas de versión, desinstalar con dependientes y arranque
/// que no se detiene por un paquete con una dependencia rota.
/// </summary>
public class ExtensionVersionsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Theory]
    [InlineData("acme.customers", "acme.customers", null)]
    [InlineData(" acme.customers >= 1.2 ", "acme.customers", "1.2.0.0")]
    [InlineData("acme.customers>=1.2.3.4", "acme.customers", "1.2.3.4")]
    public void Dependencies_parse_with_an_optional_minimum_version(string text, string id, string? min)
    {
        var dependency = ExtensionDependency.Parse(text);
        Assert.Equal(id, dependency.Id);
        Assert.Equal(min is null ? null : Version.Parse(min), dependency.MinVersion);
    }

    [Theory]
    [InlineData("")]
    [InlineData(">=1.0")]
    [InlineData("acme.customers>=")]
    [InlineData("acme.customers>=1")]
    [InlineData("acme.customers>=1.2.3.4.5")]
    [InlineData("acme.customers>1.2")]
    [InlineData("acme customers")]
    public void Badly_written_dependencies_are_rejected(string text)
        => Assert.False(ExtensionDependency.TryParse(text, out _, out var error) || error is null);

    [Fact]
    public void Versions_compare_ignoring_missing_numbers_and_prereleases_are_lower()
    {
        Assert.Equal(0, ExtensionVersion.Compare(new Version(1, 2), new Version(1, 2, 0, 0)));
        Assert.True(ExtensionVersion.Compare(new Version(1, 10), new Version(1, 9, 9)) > 0);
        Assert.True(ExtensionDependency.Parse("x>=1.2").IsSatisfiedBy(new Version(1, 2, 0, 0)));
        Assert.False(ExtensionDependency.Parse("x>=1.2.1").IsSatisfiedBy(new Version(1, 2)));
        Assert.True(ExtensionVersion.ComparePackage("1.2.0-beta1", "1.2.0") < 0);
        Assert.True(ExtensionVersion.ComparePackage("1.2.0-beta2", "1.2.0-beta1") > 0);
        Assert.True(ExtensionVersion.ComparePackage("1.2.1-beta", "1.2.0") > 0);
        Assert.Equal("1.2.0", ExtensionVersion.Format(new Version(1, 2)));
        Assert.Equal("1.2.3.4", ExtensionVersion.Format(new Version(1, 2, 3, 4)));
    }

    // --- Compilador -------------------------------------------------------------------------------------------------

    private static System.Reflection.Assembly Extension(string id, string version, params string[] dependencies)
    {
        var list = string.Join(", ", dependencies.Select(d => $"\"{d}\""));
        return DynamicAssembly.Load(DynamicAssembly.CompileBytes(id, $$"""
            [assembly: Extension("{{id}}", Dependencies = new string[] { {{list}} })]
            [assembly: System.Reflection.AssemblyVersion("{{version}}")]
            """, $"Ver_{id.Replace('.', '_')}_{Guid.NewGuid():N}", withExtensionAttribute: false));
    }

    [Fact]
    public void Compiler_reports_WK0290_for_bad_repeated_or_own_dependencies()
    {
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(
            Extension("wk.base", "1.0.0"),
            Extension("wk.bad", "1.0.0", "wk.base>=x", "wk.bad", "wk.base", "wk.base>=1.0"))).Errors;
        Assert.Equal(3, errors.Count(e => e.Code == MetadataErrorCodes.InvalidDependency));
        Assert.All(errors, e => Assert.Equal(MetadataErrorCodes.InvalidDependency, e.Code));
    }

    [Fact]
    public void Compiler_reports_WK0291_for_missing_or_too_old_dependencies()
    {
        MetadataCompiler.Compile(Extension("wk.base2", "1.2.0"), Extension("wk.ok", "1.0.0", "wk.base2>=1.2"));

        var missing = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(Extension("wk.alone", "1.0.0", "wk.nowhere"))).Errors.Single();
        Assert.Equal(MetadataErrorCodes.MissingDependency, missing.Code);
        Assert.Contains("wk.nowhere", missing.Message);

        var old = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(Extension("wk.base3", "1.1.0"), Extension("wk.new", "1.0.0", "wk.base3>=1.2"))).Errors.Single();
        Assert.Equal(MetadataErrorCodes.MissingDependency, old.Code);
        Assert.Contains("1.2.0 or later; 1.1.0 is installed", old.Message);
    }

    [Fact]
    public void Compiler_reports_WK0292_once_per_cycle()
    {
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(
            Extension("wk.a", "1.0.0", "wk.b"), Extension("wk.b", "1.0.0", "wk.c"), Extension("wk.c", "1.0.0", "wk.a"))).Errors;
        var cycle = Assert.Single(errors);
        Assert.Equal(MetadataErrorCodes.DependencyCycle, cycle.Code);
        Assert.Contains("wk.a", cycle.Message);
        Assert.Contains("wk.c", cycle.Message);
    }

    // --- Validador ----------------------------------------------------------------------------------------------------

    /// <summary>Una extensión con una tabla, como imagen para empaquetar.</summary>
    private static byte[] Image(string id, string version, string table, string dependencies = "", string extra = "", IEnumerable<byte[]>? references = null)
        => DynamicAssembly.CompileBytes(id, $$"""
            [assembly: Extension("{{id}}", Dependencies = new string[] { {{dependencies}} })]
            [assembly: System.Reflection.AssemblyVersion("{{version}}")]
            namespace {{Namespace(id)}};
            [Table("{{table}}"), Caption("{{table}}")]
            public class Row : TableEntity
            {
                [Key, MaxLength(20)] [Field("code")] public string Code { get; set; } = "";
                {{extra}}
            }
            [Page, Caption("{{table}} list")]
            public class RowList : ListPage<Row>
            {
                protected override void Build(ListBuilder<Row> list) { list.Column(r => r.Code); }
            }
            """, Namespace(id), withExtensionAttribute: false, references: references);

    private static string Namespace(string id) => string.Concat(id.Split('.').Select(p => char.ToUpperInvariant(p[0]) + p[1..]));

    private static byte[] Package(string id, string version, byte[] image) => TestPackages.Build(id, version, (Namespace(id), image));

    [Fact]
    public void Validator_checks_package_version_dependency_versions_downgrades_and_dependents()
    {
        var validator = new ExtensionValidator();
        var system = typeof(ExtensionCatalog).Assembly;
        var base110 = DynamicAssembly.Load(Image("vv.base", "1.1.0", "vv_item"), "VvBase");
        var dependent = DynamicAssembly.Load(Image("vv.dep", "1.0.0", "vv_note", "\"vv.base>=1.1\""), "VvDep");

        // El nuspec dice 1.2.0 y el ensamblado 1.1.0.
        var mismatch = validator.Validate(Package("vv.base", "1.2.0", Image("vv.base", "1.1.0", "vv_item")), [system]);
        Assert.False(mismatch.IsValid);
        Assert.Contains(mismatch.Messages, m => m.StartsWith("ERR The package version 1.2.0 must equal the assembly version 1.1.0"));

        // Dependencia demasiado vieja.
        var needsNew = validator.Validate(Package("vv.other", "1.0.0", Image("vv.other", "1.0.0", "vv_other", "\"vv.base>=2.0\"")), [system, base110]);
        Assert.False(needsNew.IsValid);
        Assert.Contains(needsNew.Messages, m => m.StartsWith("ERR Dependency 'vv.base' must be 2.0.0 or later; 1.1.0 is installed"));
        var fine = validator.Validate(Package("vv.other", "1.0.0", Image("vv.other", "1.0.0", "vv_other", "\"vv.base>=1.1\"")), [system, base110]);
        Assert.True(fine.IsValid, fine.Report);
        Assert.Contains(fine.Messages, m => m == "OK  Dependency 'vv.base' >= 1.1.0 is installed (1.1.0).");

        // Bajar de versión no se permite; la misma versión avisa; una mayor actualiza.
        var lower = validator.Validate(Package("vv.base", "1.0.0", Image("vv.base", "1.0.0", "vv_item")), [system, base110]);
        Assert.False(lower.IsValid);
        Assert.Contains(lower.Messages, m => m.StartsWith("ERR Version 1.0.0 is lower than the installed 1.1.0"));
        var same = validator.Validate(Package("vv.base", "1.1.0", Image("vv.base", "1.1.0", "vv_item")), [system, base110]);
        Assert.True(same.IsValid, same.Report);
        Assert.Contains(same.Messages, m => m.StartsWith("WARN Same version"));
        var higher = validator.Validate(Package("vv.base", "1.2.0-beta1", Image("vv.base", "1.2.0", "vv_item")), [system, base110]);
        Assert.True(higher.IsValid, higher.Report);
        Assert.Contains(higher.Messages, m => m == "OK  Upgrades the installed version 1.1.0 to 1.2.0.");

        // Una instalada que depende de ella pide más de lo que trae el paquete (una 1.1.0 que pasa a… 1.1.0 vale; con
        // vv.dep pidiendo >= 1.1, sustituir vv.base por una versión menor ya lo rechaza la regla de bajada).
        var withDependent = validator.Validate(Package("vv.base", "1.1.5", Image("vv.base", "1.1.5", "vv_item")), [system, base110, dependent]);
        Assert.True(withDependent.IsValid, withDependent.Report);
    }

    // --- Catálogo -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Install_replace_uninstall_and_startup_respect_dependencies()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 13, 9, 0, 0, TimeSpan.Zero));
        await using var provider = PlatformServices.Build(pg, clock);
        var registry = await PlatformServices.StartAsync(provider);
        var environment = registry.Default;
        await using var session = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var service = session.ServiceProvider.GetRequiredService<ExtensionPackageService>();
        var job = session.ServiceProvider.GetRequiredService<ExtensionValidationJob>();
        var models = session.ServiceProvider.GetRequiredService<IMetadataModelProvider>();

        async Task<ExtensionPackage> Upload(string id, string version, byte[] image, bool expectValid = true)
        {
            var package = await service.UploadAsync($"{id}.{version}.nupkg", new MemoryStream(Package(id, version, image)));
            await job.ValidateAsync(environment.Name, package.SystemId, CancellationToken.None);
            var row = (await service.ListAsync()).Single(p => p.SystemId == package.SystemId);
            Assert.True(expectValid == (row.Status == PackageStatus.Valid), row.Report);
            return row;
        }

        // La base y una extensión que depende de ella con una relación a su tabla.
        var base1 = await Upload("lc.base", "1.0.0", Image("lc.base", "1.0.0", "lc_item"));
        await service.InstallAsync(base1.SystemId);
        var baseImage = Image("lc.base", "1.1.0", "lc_item", extra: "[MaxLength(30)] [Field(\"name\")] public string Name { get; set; } = \"\";");
        var depImage = Image("lc.dep", "1.0.0", "lc_note", "\"lc.base>=1.0\"",
            "[MaxLength(20)] [Field(\"item_code\")] [TableRelation(typeof(LcBase.Row))] public string ItemCode { get; set; } = \"\";",
            references: [Image("lc.base", "1.0.0", "lc_item")]);
        var dep = await Upload("lc.dep", "1.0.0", depImage);
        await service.InstallAsync(dep.SystemId);
        Assert.Contains(models.Current.Extensions, e => e.Id == "lc.dep");

        // Una versión nueva de la base vuelve a cargar la dependiente, que enlaza con el ensamblado nuevo.
        var base2 = await Upload("lc.base", "1.1.0", baseImage);
        await service.InstallAsync(base2.SystemId);
        var note = models.Current.Tables.Single(t => t.Name == "lc_note");
        var item = models.Current.Tables.Single(t => t.Name == "lc_item");
        Assert.NotNull(item.Field("Name"));
        Assert.Same(item, note.Field("ItemCode").Relation!.Table);

        // Bajar de versión: la validación lo marca inválido y la instalación lo rechaza aunque se fuerce el estado.
        var older = await Upload("lc.base", "1.0.1", Image("lc.base", "1.0.1", "lc_item"), expectValid: false);
        Assert.Contains("lower than the installed 1.1.0", older.Report);
        await using (var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync())
            await context.Set<ExtensionPackage>().Where(p => p.SystemId == older.SystemId).ExecuteUpdateAsync(u => u.SetProperty(p => p.Status, PackageStatus.Valid));
        var refused = await Assert.ThrowsAsync<ExtensionVersionException>(() => service.InstallAsync(older.SystemId));
        Assert.Contains("lower than the installed 1.1.0", refused.Message);
        Assert.NotNull(models.Current.Tables.Single(t => t.Name == "lc_item").Field("Name"));
        Assert.Contains(models.Current.Extensions, e => e.Id == "lc.dep");

        // Desinstalar la base con una dependiente instalada se rechaza con su nombre; con dependientes, salen las dos.
        var blocked = await Assert.ThrowsAsync<InvalidOperationException>(() => service.UninstallAsync(base2.SystemId));
        Assert.Contains("lc.dep", blocked.Message);
        var removed = await service.UninstallAsync(base2.SystemId, withDependents: true);
        Assert.Equal(["lc.base", "lc.dep"], removed);
        Assert.DoesNotContain(models.Current.Extensions, e => e.Id is "lc.base" or "lc.dep");
        var rows = await service.ListAsync();
        Assert.Equal(PackageStatus.Uninstalled, rows.Single(p => p.SystemId == dep.SystemId).Status);
        Assert.Contains("Uninstalled with lc.base", rows.Single(p => p.SystemId == dep.SystemId).Report);

        // Arranque con una dependencia que falta: la dependiente queda Failed y el entorno arranca igual.
        await service.InstallAsync(base2.SystemId);
        await service.InstallAsync(dep.SystemId);
        await using (var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync())
            await context.Set<ExtensionPackage>().Where(p => p.SystemId == base2.SystemId).ExecuteUpdateAsync(u => u.SetProperty(p => p.Status, PackageStatus.Uninstalled));
        await using var restarted = PlatformServices.Build(pg, clock);
        var restartedRegistry = await PlatformServices.StartAsync(restarted);
        var after = restartedRegistry.Find(environment.Name)!;
        Assert.DoesNotContain(after.Models.Current.Extensions, e => e.Id is "lc.base" or "lc.dep");
        await using var check = await after.CreateScope(restarted.GetRequiredService<IServiceScopeFactory>()).ServiceProvider
            .GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
        var failed = await check.Set<ExtensionPackage>().SingleAsync(p => p.SystemId == dep.SystemId);
        Assert.Equal(PackageStatus.Failed, failed.Status);
        Assert.Contains("needs 'lc.base>=1.0.0', which is not installed", failed.Report);
    }

    [Fact]
    public async Task Validation_lists_the_schema_plan_without_applying_it()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 13, 9, 0, 0, TimeSpan.Zero));
        await using var provider = PlatformServices.Build(pg, clock);
        var registry = await PlatformServices.StartAsync(provider);
        var environment = registry.Default;
        await using var session = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var service = session.ServiceProvider.GetRequiredService<ExtensionPackageService>();
        var job = session.ServiceProvider.GetRequiredService<ExtensionValidationJob>();
        var factory = session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();

        async Task<ExtensionPackage> Validate(string version, string extra)
        {
            var package = await service.UploadAsync($"sp.base.{version}.nupkg", new MemoryStream(Package("sp.base", version, Image("sp.base", version, "sp_item", extra: extra))));
            await job.ValidateAsync(environment.Name, package.SystemId, CancellationToken.None);
            return (await service.ListAsync()).Single(p => p.SystemId == package.SystemId);
        }

        async Task<int> ColumnsAsync()
        {
            await using var context = await factory.CreateDbContextAsync();
            return await context.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM information_schema.columns WHERE table_schema = 'sp_base'").SingleAsync();
        }

        // Primera versión: crea el esquema y la tabla; validar no crea nada.
        var first = await Validate("1.0.0", "[MaxLength(40)] [Field(\"note\")] public string Note { get; set; } = \"\";");
        Assert.Equal(PackageStatus.Valid, first.Status);
        Assert.Contains("OK  Schema:", first.Report);
        Assert.Contains("+ schema sp_base", first.Report);
        Assert.Contains("+ table sp_base.sp_item", first.Report);
        Assert.Equal(0, await ColumnsAsync());
        await service.InstallAsync(first.SystemId);
        var installedColumns = await ColumnsAsync();
        Assert.True(installedColumns > 0);

        // Una columna nueva: se lista con su tipo.
        var added = await Validate("1.1.0", "[MaxLength(40)] [Field(\"note\")] public string Note { get; set; } = \"\"; [Field(\"qty\")] public int Qty { get; set; }");
        Assert.Equal(PackageStatus.Valid, added.Status);
        Assert.Contains("+ column sp_base.sp_item.qty (integer, default 0)", added.Report);
        Assert.Equal(installedColumns, await ColumnsAsync());

        // Acortar una columna es destructivo: el paquete queda inválido antes de instalarlo.
        var shorter = await Validate("1.2.0", "[MaxLength(10)] [Field(\"note\")] public string Note { get; set; } = \"\";");
        Assert.Equal(PackageStatus.Invalid, shorter.Status);
        Assert.Contains("ERR Schema: destructive change sp_base.sp_item.note", shorter.Report);

        // Un borrado declarado se aplica, pero avisa de que pierde los datos.
        var removed = await Validate("1.3.0", "[Obsoleted(ObsoleteState.Removed), MaxLength(40)] [Field(\"note\")] public string Note { get; set; } = \"\";");
        Assert.Equal(PackageStatus.Valid, removed.Status);
        Assert.Contains("- column sp_base.sp_item.note (declared removed: its data is deleted)", removed.Report);
        Assert.Contains("WARN Schema: column sp_base.sp_item.note", removed.Report);
        Assert.Equal(installedColumns, await ColumnsAsync());
    }
}
