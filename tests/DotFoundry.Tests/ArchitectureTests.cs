using System.Xml.Linq;

namespace DotFoundry.Tests;

/// <summary>
/// El framework no depende del Hub (24/11/2026): solo <c>DotFoundry.Hub</c> referencia el SDK de Dynasoft Hub, y solo el host
/// web (y estas pruebas) referencian <c>DotFoundry.Hub</c>, con la condición que permite compilar sin él.
/// </summary>
public class ArchitectureTests
{
    private static string Root
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "DotFoundry.slnx")))
                directory = directory.Parent;
            return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
        }
    }

    private static IEnumerable<(string Project, XDocument Xml)> Projects()
        => new[] { "src", Path.Combine("tests", "Fixtures"), "templates", "tools" }
            .Select(folder => Path.Combine(Root, folder))
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.csproj", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Select(path => (Path.GetFileNameWithoutExtension(path), XDocument.Load(path)));

    [Fact]
    public void Only_DotFoundry_Hub_references_the_Dynasoft_Hub_sdk()
    {
        var offenders = Projects()
            .Where(p => p.Project != "DotFoundry.Hub")
            .Where(p => p.Xml.Descendants("PackageReference").Any(r => ((string?)r.Attribute("Include"))?.StartsWith("Dynasoft.Hub.", StringComparison.OrdinalIgnoreCase) == true))
            .Select(p => p.Project)
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void Only_the_web_host_references_DotFoundry_Hub_and_it_can_be_left_out()
    {
        var references = Projects()
            .Where(p => p.Xml.Descendants("ProjectReference").Any(r => ((string?)r.Attribute("Include"))?.Contains("DotFoundry.Hub.csproj") == true))
            .ToList();
        var host = Assert.Single(references);
        Assert.Equal("DotFoundry.Host.Web", host.Project);
        var group = host.Xml.Descendants("ProjectReference").First(r => ((string?)r.Attribute("Include"))!.Contains("DotFoundry.Hub.csproj")).Parent!;
        Assert.Contains("DotFoundryHub", (string?)group.Attribute("Condition"));
    }
}
