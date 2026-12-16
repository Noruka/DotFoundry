using System.Reflection;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tests.Support;
using Xunit;

namespace DotFoundry.Tests;

/// <summary>Search groups declared by extensions (<c>UsageCategoryDefinition</c>), DF0460.</summary>
public class UsageCategoryTests
{
    private const string Table = """
        [Table("vehicle")] public class Vehicle : TableEntity { [Key, MaxLength(10), Field("no")] public string No { get; set; } = ""; }
        """;

    [Fact]
    public void Pages_and_reports_can_use_a_category_of_their_extension()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.cat", Table + """
            [Caption("Fleet")] public sealed class FleetCategory : UsageCategoryDefinition;
            public sealed class SpareParts : UsageCategoryDefinition;
            [Page(typeof(FleetCategory))] public class VehicleList : ListPage<Vehicle> { protected override void Build(ListBuilder<Vehicle> list) => list.Column(v => v.No); }
            [Page(UsageCategory.Lists)] public class VehicleLookup : ListPage<Vehicle> { protected override void Build(ListBuilder<Vehicle> list) => list.Column(v => v.No); }
            [Report("vehicles", typeof(FleetCategory))] public class VehicleReport : ReportDefinition { protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<Vehicle>(); }
            """));

        var list = model.Pages.Single(p => p.ClrType.Name == "VehicleList");
        Assert.True(list.Searchable);
        Assert.Equal(UsageCategory.None, list.Category);
        Assert.Equal("Fleet", list.CustomCategory!.SourceCaption);
        Assert.Equal("FleetCategory", list.CustomCategory.Name);
        Assert.Null(model.Pages.Single(p => p.ClrType.Name == "VehicleLookup").CustomCategory);

        var report = model.Reports.Single();
        Assert.True(report.Searchable);
        Assert.Same(list.CustomCategory, report.CustomCategory);

        // Every declared category is in the model, used or not; without [Caption], the class name in words.
        Assert.Equal(["Fleet", "Spare Parts"], model.UsageCategories.Select(c => c.SourceCaption).Order());
        Assert.Contains("Spare Parts", TranslatableTexts.Of(model, list.ClrType.Assembly));
    }

    [Fact]
    public void An_extension_can_use_the_category_of_one_it_depends_on()
    {
        var fleet = DynamicAssembly.CompileBytes("t.fleet", Table + """
            [Caption("Fleet")] public sealed class FleetCategory : UsageCategoryDefinition;
            """, assemblyName: "CatFleet");
        var maintenance = DynamicAssembly.CompileBytes("t.maintenance", """
            [assembly: Extension("t.maintenance", Dependencies = ["t.fleet"])]
            [Page(typeof(FleetCategory))] public class ServiceList : ListPage<Vehicle> { protected override void Build(ListBuilder<Vehicle> list) => list.Column(v => v.No); }
            """, assemblyName: "CatMaintenance", withExtensionAttribute: false, references: [fleet]);

        var fleetAssembly = DynamicAssembly.Load(fleet, "CatFleet");
        var maintenanceAssembly = new ResolvingLoadContext(fleetAssembly).LoadFromStream(new MemoryStream(maintenance));
        var model = MetadataCompiler.Compile(fleetAssembly, maintenanceAssembly);

        var page = model.Pages.Single(p => p.ClrType.Name == "ServiceList");
        Assert.Equal("t.fleet", page.CustomCategory!.Extension.Id);
        Assert.Single(model.UsageCategories);
    }

    [Theory]
    [InlineData("public class NotACategory { }", "does not derive from UsageCategoryDefinition")]
    [InlineData("public abstract class NotACategory : UsageCategoryDefinition { }", "is abstract")]
    public void A_type_that_is_not_a_category_is_DF0460(string declaration, string message)
    {
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.catbad", Table + declaration + """
            [Page(typeof(NotACategory))] public class VehicleList : ListPage<Vehicle> { protected override void Build(ListBuilder<Vehicle> list) => list.Column(v => v.No); }
            [Report("vehicles", typeof(NotACategory))] public class VehicleReport : ReportDefinition { protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<Vehicle>(); }
            """)));
        Assert.Equal(2, error.Errors.Count(e => e.Code == MetadataErrorCodes.InvalidUsageCategory && e.Message.Contains(message)));
    }

    private sealed class ResolvingLoadContext(Assembly dependency) : System.Runtime.Loader.AssemblyLoadContext("categories", isCollectible: false)
    {
        protected override Assembly? Load(AssemblyName name) => name.Name == dependency.GetName().Name ? dependency : null;
    }
}
