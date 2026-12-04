using System.IO.Compression;
using System.Xml.Linq;

namespace DotFoundry.Runtime.Extensions;

/// <summary>Lo que dice el <c>.nuspec</c> del paquete.</summary>
public sealed record PackageManifest(string Id, string Version, string? Description);

/// <summary>El contenido útil de un paquete: su manifiesto y los ensamblados de su carpeta <c>lib/</c>, por nombre simple.</summary>
public sealed record PackageContents(PackageManifest Manifest, IReadOnlyDictionary<string, byte[]> Assemblies);

/// <summary>Un paquete que no es un <c>.nupkg</c> de extensión (sin nuspec, sin ensamblados, mal formado).</summary>
public sealed class PackageFormatException(string message) : Exception(message);

/// <summary>Lee un <c>.nupkg</c> (un zip con un <c>.nuspec</c> y <c>lib/&lt;tfm&gt;/*.dll</c>) sin depender de NuGet.</summary>
public static class ExtensionPackageReader
{
    public const string TargetFramework = "net10.0";

    public static PackageContents Read(byte[] package)
    {
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        }
        catch (InvalidDataException ex)
        {
            throw new PackageFormatException("The file is not a .nupkg (zip) package: " + ex.Message);
        }

        using (zip)
        {
            var nuspec = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase) && !e.FullName.Contains('/'))
                ?? throw new PackageFormatException("The package has no .nuspec manifest at its root.");
            var manifest = ReadManifest(nuspec);

            var libs = zip.Entries.Where(e => e.FullName.StartsWith("lib/", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).ToList();
            var framework = libs.Select(e => e.FullName.Split('/')[1]).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(f => string.Equals(f, TargetFramework, StringComparison.OrdinalIgnoreCase)).ThenByDescending(f => f, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault() ?? throw new PackageFormatException("The package has no assemblies under lib/.");

            var assemblies = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in libs.Where(e => string.Equals(e.FullName.Split('/')[1], framework, StringComparison.OrdinalIgnoreCase)))
            {
                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                assemblies[Path.GetFileNameWithoutExtension(entry.Name)] = buffer.ToArray();
            }
            return new PackageContents(manifest, assemblies);
        }
    }

    private static PackageManifest ReadManifest(ZipArchiveEntry entry)
    {
        XDocument document;
        using (var stream = entry.Open())
        {
            try
            {
                document = XDocument.Load(stream);
            }
            catch (System.Xml.XmlException ex)
            {
                throw new PackageFormatException("The .nuspec is not valid XML: " + ex.Message);
            }
        }
        var metadata = document.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata")
            ?? throw new PackageFormatException("The .nuspec has no <metadata> element.");
        string? Value(string name) => metadata.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();
        var id = Value("id");
        var version = Value("version");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(version))
            throw new PackageFormatException("The .nuspec must declare <id> and <version>.");
        return new PackageManifest(id, version, Value("description"));
    }
}
