using System.Reflection;
using System.Runtime.Loader;
using DotFoundry.Metadata;

namespace DotFoundry.Cli;

/// <summary>
/// <c>dotnet dotfoundry check &lt;ensamblado&gt;</c> (03/12/2026, hallazgo 19 del informe de solidez): compila el modelo de una
/// extensión ya construida con el mismo compilador de metadatos que la plataforma, así que salen todos los errores
/// <c>DF</c> del modelo, no solo los que ve el analizador al compilar C#. Las demás extensiones de la carpeta del ensamblado
/// (sus dependencias) entran en el modelo; la plataforma no. Devuelve 0 sin errores y 1 con ellos.
/// </summary>
public static class ExtensionCheck
{
    public static int Run(string path, TextWriter output, TextWriter error)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new CliException(CliErrors.CheckFailed, Texts.T("The assembly {0} does not exist: build the extension first.", full));
        var folder = Path.GetDirectoryName(full)!;
        var context = new FolderLoadContext(folder);
        Assembly extension;
        try
        {
            extension = context.LoadFromAssemblyPath(full);
        }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException)
        {
            throw new CliException(CliErrors.CheckFailed, Texts.T("{0} is not a .NET assembly: {1}", full, ex.Message));
        }
        if (extension.GetCustomAttribute<DotFoundry.Extensions.ExtensionAttribute>() is null)
            throw new CliException(CliErrors.CheckFailed, Texts.T("{0} has no [Extension] attribute: it is not a DotFoundry extension.", Path.GetFileName(full)));

        // Las extensiones de la misma carpeta (las referenciadas se copian al compilar) son sus dependencias.
        var dependencies = Directory.EnumerateFiles(folder, "*.dll")
            .Where(f => !string.Equals(f, full, StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(f).StartsWith("DotFoundry.", StringComparison.Ordinal))
            .Select(f => TryLoad(context, f))
            .Where(a => a?.GetCustomAttribute<DotFoundry.Extensions.ExtensionAttribute>() is not null)
            .Cast<Assembly>()
            .ToList();
        try
        {
            var model = MetadataCompiler.Compile([.. dependencies, extension]);
            output.WriteLine(Texts.T("{0}: the model compiles without errors ({1} tables, {2} pages).", Path.GetFileName(full), model.Tables.Count, model.Pages.Count));
            return 0;
        }
        catch (MetadataException ex)
        {
            foreach (var problem in ex.Errors)
                error.WriteLine($"error {problem}");
            error.WriteLine(Texts.T("{0}: {1} model error(s).", Path.GetFileName(full), ex.Errors.Count));
            return 1;
        }
    }

    private static Assembly? TryLoad(AssemblyLoadContext context, string file)
    {
        try
        {
            return context.LoadFromAssemblyPath(file);
        }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException)
        {
            return null;
        }
    }

    /// <summary>
    /// Carga lo de la carpeta de la extensión, salvo DotFoundry.Sdk y lo demás de la plataforma, que son los de la
    /// herramienta: así los atributos son los mismos tipos que lee el compilador.
    /// </summary>
    private sealed class FolderLoadContext(string folder) : AssemblyLoadContext("dotfoundry-check")
    {
        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name is { } simple && (simple.StartsWith("DotFoundry.", StringComparison.Ordinal) || Default.Assemblies.Any(a => a.GetName().Name == simple)))
                return null;
            var file = Path.Combine(folder, name.Name + ".dll");
            return File.Exists(file) ? LoadFromAssemblyPath(file) : null;
        }
    }
}
