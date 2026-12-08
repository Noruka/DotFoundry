using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// Whether an extension assembly can be debugged: it needs a portable PDB, embedded in the assembly
/// (<c>&lt;DebugType&gt;embedded&lt;/DebugType&gt;</c>, what the template sets) or as a <c>.pdb</c> next to it in the package.
/// </summary>
public static class PackageSymbols
{
    public static bool HasEmbeddedPdb(byte[] assembly)
    {
        try
        {
            using var reader = new PEReader(new MemoryStream(assembly, writable: false));
            return reader.ReadDebugDirectory().Any(d => d.Type == DebugDirectoryEntryType.EmbeddedPortablePdb);
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    /// <summary>Whether a separate PDB belongs to that assembly: the PDB id recorded in the assembly matches the file's.</summary>
    public static bool Matches(byte[] assembly, byte[] pdb)
    {
        try
        {
            using var reader = new PEReader(new MemoryStream(assembly, writable: false));
            var codeView = reader.ReadDebugDirectory().FirstOrDefault(d => d.Type == DebugDirectoryEntryType.CodeView);
            if (codeView.Type != DebugDirectoryEntryType.CodeView)
                return false;
            var expected = reader.ReadCodeViewDebugDirectoryData(codeView).Guid;
            using var provider = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(pdb, writable: false));
            var id = new BlobContentId(provider.GetMetadataReader().DebugMetadataHeader!.Id);
            return id.Guid == expected;
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException)
        {
            return false;
        }
    }
}
