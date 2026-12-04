using DotFoundry.Testing;

namespace Acme.Template.Tests;

/// <summary>No database: the extension compiles as the platform compiles it, and its package passes the Extensions validation.</summary>
public class ModelTests
{
    [Fact]
    public void The_extension_compiles_without_metadata_errors()
    {
//#if (sample)
        var model = DotFoundryAssert.CompilesWithoutErrors(typeof(Item).Assembly);
        Assert.NotNull(model.FindTable(typeof(Item)));
        Assert.NotNull(model.FindPage(typeof(ItemCard).FullName!));
//#else
        // The extension declares no types yet, so its assembly is loaded by name.
        DotFoundryAssert.CompilesWithoutErrors(System.Reflection.Assembly.Load("Acme.Template"));
//#endif
    }

    [Fact]
    public void The_built_package_is_valid()
        => DotFoundryAssert.PackageIsValid(DotFoundryPackages.Built("acme.template"));
}
