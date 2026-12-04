using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using DotFoundry.Tables;

namespace DotFoundry.Tests.Support;

/// <summary>
/// Compila una extensión a partir de código C# en la propia prueba, para declarar tablas distintas (una versión y la
/// siguiente) sin ensuciar el proyecto de pruebas con decenas de clases.
/// </summary>
public static class DynamicAssembly
{
    public static Assembly Compile(string extensionId, string code, string assemblyName = "Dynamic", IEnumerable<byte[]>? references = null)
        => Load(CompileBytes(extensionId, code, assemblyName, references: references), assemblyName);

    public static Assembly Load(byte[] image, string assemblyName = "Dynamic")
        => new AssemblyLoadContext(assemblyName, isCollectible: false).LoadFromStream(new MemoryStream(image));

    /// <summary>
    /// El ensamblado como bytes, para meterlo en un paquete .nupkg de prueba. <paramref name="references"/> son las imágenes
    /// de otros ensamblados dinámicos (otra extensión de la que esta depende).
    /// </summary>
    public static byte[] CompileBytes(string extensionId, string code, string assemblyName = "Dynamic", bool withExtensionAttribute = true, IEnumerable<byte[]>? references = null)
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
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .Cast<MetadataReference>()
            .Append(MetadataReference.CreateFromFile(typeof(TableEntity).Assembly.Location))
            // Aún no cargado cuando la primera prueba que se ejecuta es de esta clase.
            .Append(MetadataReference.CreateFromFile(typeof(System.ComponentModel.DataAnnotations.KeyAttribute).Assembly.Location))
            // Las páginas usan expresiones (list.Column(t => t.X)); tampoco tienen por qué estar cargadas aún.
            .Append(MetadataReference.CreateFromFile(typeof(System.Linq.Expressions.Expression).Assembly.Location))
            .Append(MetadataReference.CreateFromFile(typeof(System.Linq.Queryable).Assembly.Location))
            .Concat((references ?? []).Select(image => MetadataReference.CreateFromImage(image)))
            .ToList();
        var compilation = CSharpCompilation.Create(assemblyName == "Dynamic" ? $"{assemblyName}_{Guid.NewGuid():N}" : assemblyName, [CSharpSyntaxTree.ParseText(source)], metadata,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        if (!result.Success)
            throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        return stream.ToArray();
    }
}
