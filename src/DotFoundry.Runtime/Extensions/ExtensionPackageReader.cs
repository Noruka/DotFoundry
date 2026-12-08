using System.IO.Compression;
using System.Xml.Linq;

namespace DotFoundry.Runtime.Extensions;

/// <summary>What the package's <c>.nuspec</c> says.</summary>
public sealed record PackageManifest(string Id, string Version, string? Description);

/// <summary>
/// The useful content of a package: its manifest, the assemblies in its <c>lib/</c> folder by simple name and the portable
/// PDB files next to them (<see cref="Symbols"/>, by the same name). An assembly can also carry its PDB embedded.
/// </summary>
public sealed record PackageContents(PackageManifest Manifest, IReadOnlyDictionary<string, byte[]> Assemblies, IReadOnlyDictionary<string, byte[]> Symbols)
{
    public PackageContents(PackageManifest manifest, IReadOnlyDictionary<string, byte[]> assemblies)
        : this(manifest, assemblies, new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)) { }

    /// <summary>The assemblies that have no symbols (neither a <c>.pdb</c> next to them nor an embedded one): they cannot be debugged.</summary>
    public IReadOnlyList<string> WithoutSymbols => [.. Assemblies
        .Where(a => !Symbols.ContainsKey(a.Key) && !PackageSymbols.HasEmbeddedPdb(a.Value))
        .Select(a => a.Key)
        .Order(StringComparer.OrdinalIgnoreCase)];
}

/// <summary>A package that is not an extension <c>.nupkg</c> (no nuspec, no assemblies, malformed).</summary>
public sealed class PackageFormatException(string message) : Exception(message);

/// <summary>Reads a <c>.nupkg</c> (a zip with a <c>.nuspec</c> and <c>lib/&lt;tfm&gt;/*.dll</c>) without depending on NuGet.</summary>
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
                assemblies[Path.GetFileNameWithoutExtension(entry.Name)] = ReadAll(entry);
            var symbols = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith($"lib/{framework}/", StringComparison.OrdinalIgnoreCase)
                         && e.FullName.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)))
            {
                // A PDB built from other sources would point lines at the wrong code: only the one the assembly records is kept.
                var name = Path.GetFileNameWithoutExtension(entry.Name);
                var pdb = ReadAll(entry);
                if (assemblies.TryGetValue(name, out var assembly) && PackageSymbols.Matches(assembly, pdb))
                    symbols[name] = pdb;
            }
            return new PackageContents(manifest, assemblies, symbols);
        }
    }

    private static byte[] ReadAll(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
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
