using System.IO.Compression;
using System.Text;

namespace DotFoundry.Tests.Support;

/// <summary>
/// Builds a minimal in-memory <c>.nupkg</c> (nuspec + lib/net10.0/*.dll), as <c>dotnet pack</c> would.
/// </summary>
public static class TestPackages
{
    public static byte[] Build(string id, string version, params (string AssemblyName, byte[] Bytes)[] assemblies)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var nuspec = new StreamWriter(zip.CreateEntry($"{id}.nuspec").Open(), Encoding.UTF8))
            {
                nuspec.Write($"""
                    <?xml version="1.0" encoding="utf-8"?>
                    <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                      <metadata>
                        <id>{id}</id>
                        <version>{version}</version>
                        <authors>tests</authors>
                        <description>Paquete de prueba</description>
                      </metadata>
                    </package>
                    """);
            }
            foreach (var (name, bytes) in assemblies)
            {
                using var entry = zip.CreateEntry($"lib/net10.0/{name}.dll").Open();
                entry.Write(bytes);
            }
        }
        return buffer.ToArray();
    }

    /// <summary>
    /// An extension with one table and its list, compiled and packaged. The assembly is not named like the real sample
    /// (Fabrikam.Vehicles, which the tests also load): two assemblies with the same name get mixed up when resolved.
    /// </summary>
    public static byte[] Vehicles(string version = "1.0.0", string extra = "") => Build("fabrikam.vehicles", version,
        ("Fabrikam.Vehicles.Pkg", DynamicAssembly.CompileBytes("fabrikam.vehicles", $$"""
            [assembly: System.Reflection.AssemblyVersion("{{AssemblyVersion(version)}}")]
            namespace Fabrikam.Vehicles;
            [Table("vehicle"), Caption("Vehicle")]
            public class Vehicle : TableEntity
            {
                [Key, MaxLength(10)] [Field("plate")] public string Plate { get; set; } = "";
                [MaxLength(60)] [Field("model")] public string Model { get; set; } = "";
                [Field("seats")] public int Seats { get; set; } = 5;
                {{extra}}
            }
            [Page, Caption("Vehicles")]
            public class VehicleList : ListPage<Vehicle>
            {
                protected override void Build(ListBuilder<Vehicle> list) { list.Column(v => v.Plate); list.Column(v => v.Model); list.Column(v => v.Seats); }
            }
            """, "Fabrikam.Vehicles.Pkg")));

    /// <summary>
    /// The assembly version matching a package version (<c>1.2.0-beta</c> → <c>1.2.0</c>), as <c>dotnet pack</c> does
    /// with &lt;Version&gt;.
    /// </summary>
    public static string AssemblyVersion(string packageVersion) => packageVersion.Split('-', '+')[0];
}
