using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using DotFoundry.Tables;

namespace DotFoundry.Tests.Support;

/// <summary>
/// Compiles an extension from C# source inside the test, to declare different tables (one version and the next)
/// without cluttering the test project with dozens of classes.
/// </summary>
public static class DynamicAssembly
{
    public static Assembly Compile(string extensionId, string code, string assemblyName = "Dynamic", IEnumerable<byte[]>? references = null,
        IReadOnlyDictionary<string, string>? resources = null)
        => Load(CompileBytes(extensionId, code, assemblyName, references: references, resources: resources), assemblyName);

    public static Assembly Load(byte[] image, string assemblyName = "Dynamic")
        => new AssemblyLoadContext(assemblyName, isCollectible: false).LoadFromStream(new MemoryStream(image));

    /// <summary>
    /// The assembly as bytes, to put in a test .nupkg package. <paramref name="references"/> are the images of other
    /// dynamic assemblies (another extension this one depends on). With <paramref name="embedPdb"/> the image carries its
    /// symbols, as the template builds them, and the source file is <c>/src/{assemblyName}/Code.cs</c>.
    /// <paramref name="resources"/> are embedded text resources by logical name (<c>Icons/truck.svg</c>).
    /// </summary>
    public static byte[] CompileBytes(string extensionId, string code, string assemblyName = "Dynamic", bool withExtensionAttribute = true, IEnumerable<byte[]>? references = null,
        bool embedPdb = false, bool optimize = false, IReadOnlyDictionary<string, string>? resources = null)
    {
        var source = $$"""
            using System;
            using System.ComponentModel.DataAnnotations;
            using DotFoundry.Extensions;
            using DotFoundry.Pages;
            using DotFoundry.Queries;
            using DotFoundry.Reports;
            using DotFoundry.Tables;
            {{(withExtensionAttribute ? $"[assembly: Extension(\"{extensionId}\")]" : "")}}
            {{code}}
            """;
        var metadata = AppDomain.CurrentDomain.GetAssemblies()
            // Only the test host's own assemblies: one a test loaded into a load context of its own may come from a folder that is gone.
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location) && AssemblyLoadContext.GetLoadContext(a) == AssemblyLoadContext.Default)
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .Cast<MetadataReference>()
            .Append(MetadataReference.CreateFromFile(typeof(TableEntity).Assembly.Location))
            // Not yet loaded when the first test to run belongs to this class.
            .Append(MetadataReference.CreateFromFile(typeof(System.ComponentModel.DataAnnotations.KeyAttribute).Assembly.Location))
            // Pages use expressions (list.Column(t => t.X)); those need not be loaded yet either.
            .Append(MetadataReference.CreateFromFile(typeof(System.Linq.Expressions.Expression).Assembly.Location))
            .Append(MetadataReference.CreateFromFile(typeof(System.Linq.Queryable).Assembly.Location))
            .Concat((references ?? []).Select(image => MetadataReference.CreateFromImage(image)))
            .ToList();
        var tree = embedPdb ? CSharpSyntaxTree.ParseText(source, path: $"/src/{assemblyName}/Code.cs", encoding: System.Text.Encoding.UTF8) : CSharpSyntaxTree.ParseText(source);
        var compilation = CSharpCompilation.Create(assemblyName == "Dynamic" ? $"{assemblyName}_{Guid.NewGuid():N}" : assemblyName, [tree], metadata,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable,
                optimizationLevel: optimize ? OptimizationLevel.Release : OptimizationLevel.Debug));
        using var stream = new MemoryStream();
        var manifest = (resources ?? new Dictionary<string, string>())
            .Select(r => new ResourceDescription(r.Key, () => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(r.Value)), isPublic: true))
            .ToList();
        var result = embedPdb
            ? compilation.Emit(stream, manifestResources: manifest, options: new Microsoft.CodeAnalysis.Emit.EmitOptions(debugInformationFormat: Microsoft.CodeAnalysis.Emit.DebugInformationFormat.Embedded))
            : compilation.Emit(stream, manifestResources: manifest);
        if (!result.Success)
            throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        return stream.ToArray();
    }
}
