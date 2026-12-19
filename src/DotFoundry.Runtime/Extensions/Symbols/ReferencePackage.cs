using System.IO.Compression;
using DotFoundry.Extensions;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace DotFoundry.Runtime.Extensions.Symbols;

/// <summary>
/// The structure of a package without its code, for an extension that declares
/// <c>[assembly: Extension(…, ShowMyCode = false)]</c>: every assembly becomes a reference assembly (types, members,
/// signatures, attributes and resources kept; every method body replaced by <c>throw null</c>; no symbols) and the
/// package loses its PDBs, sources and signature. A project can compile against it but not run, read or debug it.
/// </summary>
public static class ReferencePackage
{
    private const string ExtensionAttributeName = "DotFoundry.Extensions." + nameof(ExtensionAttribute);

    /// <summary>
    /// Whether the package's extension assembly declares <c>ShowMyCode = false</c>. Assemblies that cannot be read, or a
    /// package without an extension assembly, show their code: there is nothing to hide.
    /// </summary>
    public static bool HidesCode(IReadOnlyDictionary<string, byte[]> assemblies)
    {
        foreach (var bytes in assemblies.Values)
        {
            try
            {
                using var module = ModuleDefinition.ReadModule(new MemoryStream(bytes), new ReaderParameters { ReadSymbols = false });
                var attribute = module.Assembly?.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == ExtensionAttributeName);
                if (attribute is null)
                    continue;
                return attribute.Properties.Any(p => p.Name == nameof(ExtensionAttribute.ShowMyCode) && p.Argument.Value is false);
            }
            catch (BadImageFormatException)
            {
            }
        }
        return false;
    }

    /// <summary>Whether a <c>.nupkg</c> hides its code (<see cref="HidesCode(IReadOnlyDictionary{string, byte[]})"/>); an unreadable package does not.</summary>
    public static bool HidesCode(byte[] package)
    {
        try
        {
            return HidesCode(ExtensionPackageReader.Read(package).Assemblies);
        }
        catch (PackageFormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// The package with every assembly under <c>lib/</c> replaced by its reference assembly, and without PDBs, source files
    /// or the package signature (which no longer matches the content).
    /// </summary>
    public static byte[] Build(byte[] package)
    {
        using var output = new MemoryStream();
        using (var source = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read))
        using (var target = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in source.Entries)
            {
                var name = entry.FullName;
                if (IsCode(name))
                    continue;
                byte[] content;
                using (var stream = entry.Open())
                using (var buffer = new MemoryStream())
                {
                    stream.CopyTo(buffer);
                    content = buffer.ToArray();
                }
                if (name.StartsWith("lib/", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    content = StripBodies(content);
                var copy = target.CreateEntry(name, CompressionLevel.Optimal);
                copy.LastWriteTime = entry.LastWriteTime;
                using var write = copy.Open();
                write.Write(content);
            }
        }
        return output.ToArray();
    }

    private static bool IsCode(string entry)
        => entry.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)
            || entry.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
            || entry.StartsWith("src/", StringComparison.OrdinalIgnoreCase)
            || string.Equals(entry, ".signature.p7s", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// An assembly with the same metadata whose method bodies only <c>throw null</c>, written without symbols (no PDB, no
    /// embedded sources) and marked with <c>[ReferenceAssembly]</c> so the runtime refuses to execute it.
    /// </summary>
    public static byte[] StripBodies(byte[] assembly)
    {
        using var module = ModuleDefinition.ReadModule(new MemoryStream(assembly), new ReaderParameters(ReadingMode.Immediate) { ReadSymbols = false, InMemory = true });
        foreach (var type in module.GetTypes())
        {
            foreach (var method in type.Methods.Where(m => m.HasBody))
            {
                var body = new MethodBody(method);
                var il = body.GetILProcessor();
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Throw);
                method.Body = body;
                method.DebugInformation.SequencePoints.Clear();
            }
        }
        const string ReferenceAssembly = "System.Runtime.CompilerServices.ReferenceAssemblyAttribute";
        if (module.Assembly.CustomAttributes.All(a => a.AttributeType.FullName != ReferenceAssembly))
        {
            // Resolved through the assembly's own core library reference, so it compiles wherever the original does.
            var attributeType = new TypeReference("System.Runtime.CompilerServices", "ReferenceAssemblyAttribute", module, module.TypeSystem.CoreLibrary);
            var constructor = new MethodReference(".ctor", module.TypeSystem.Void, attributeType) { HasThis = true };
            module.Assembly.CustomAttributes.Add(new CustomAttribute(constructor));
        }
        using var output = new MemoryStream();
        module.Write(output, new WriterParameters { WriteSymbols = false });
        return output.ToArray();
    }
}
