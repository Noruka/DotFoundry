using System.Reflection;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Extensions;

namespace DotFoundry.Testing;

/// <summary>
/// Comprobaciones de una extensión sin base de datos: que su modelo compila sin errores DF y que su <c>.nupkg</c> pasa la
/// validación de la página <i>Extensions</i>. Fallan con DF0301 y el informe completo.
/// </summary>
public static class DotFoundryAssert
{
    /// <summary>
    /// El modelo de la extensión (con sus dependencias, si las tiene) compila como lo compila la plataforma; devuelve el
    /// modelo para seguir comprobando lo que declara.
    /// </summary>
    public static MetadataModel CompilesWithoutErrors(Assembly extension, params Assembly[] dependencies)
    {
        try
        {
            return MetadataCompiler.Compile([.. dependencies, extension]);
        }
        catch (MetadataException ex)
        {
            throw new DotFoundryTestException(DotFoundryTestErrors.ExtensionInvalid,
                $"The extension does not compile as a model:{Environment.NewLine}{string.Join(Environment.NewLine, ex.Errors)}");
        }
    }

    /// <summary>
    /// El paquete valida como al subirlo (formato, id, ensamblados, modelo junto a la plataforma y lo instalado). Las
    /// extensiones de las que depende se pasan en <paramref name="installed"/>.
    /// </summary>
    public static ExtensionValidation PackageIsValid(string packagePath, params Assembly[] installed)
        => PackageIsValid(File.ReadAllBytes(packagePath), installed);

    public static ExtensionValidation PackageIsValid(byte[] package, params Assembly[] installed)
    {
        var result = new ExtensionValidator().Validate(package, [typeof(ExtensionCatalog).Assembly, .. installed]);
        if (!result.IsValid)
            throw new DotFoundryTestException(DotFoundryTestErrors.ExtensionInvalid, $"The package is not valid:{Environment.NewLine}{result.Report}");
        return result;
    }
}

/// <summary>Encuentra los paquetes que deja el build de una extensión (<c>GeneratePackageOnBuild</c> o <c>dotnet pack</c>).</summary>
public static class DotFoundryPackages
{
    /// <summary>
    /// El <c>.nupkg</c> de la extensión <paramref name="id"/> (el id del paquete, en minúsculas) más reciente en una carpeta
    /// <c>bin/&lt;configuración&gt;</c> del repositorio: busca hacia arriba desde la carpeta de las pruebas.
    /// </summary>
    public static string Built(string id)
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Name ?? "Debug";   // bin/<configuración>/net10.0
        var pattern = $"{id.ToLowerInvariant()}.*.nupkg";
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var found = directory.EnumerateDirectories()
                .Where(d => d.Name is not ("bin" or "obj" or "node_modules" or ".git"))
                .Select(d => Path.Combine(d.FullName, "bin", configuration))
                .Where(Directory.Exists)
                .SelectMany(d => Directory.EnumerateFiles(d, pattern))
                .Where(f => Path.GetFileName(f)[(id.Length + 1)..].Length > 6 && char.IsDigit(Path.GetFileName(f)[id.Length + 1]))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (found is not null)
                return found;
        }
        throw new FileNotFoundException($"No {pattern} under a bin/{configuration} folder above {AppContext.BaseDirectory}: build the extension with GeneratePackageOnBuild or run dotnet pack.");
    }
}
