using System.Reflection;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Extensions;

namespace DotFoundry.Testing;

/// <summary>
/// Checks on an extension without a database: its model compiles without DF errors and its <c>.nupkg</c> passes the
/// validation of the <i>Extensions</i> page. They fail with DF0301 and the full report.
/// </summary>
public static class DotFoundryAssert
{
    /// <summary>
    /// The extension's model (with its dependencies, if any) compiles as the platform compiles it; returns the model to
    /// keep checking what it declares.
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
    /// The package validates as it would on upload (format, id, assemblies, model together with the platform and what is
    /// installed). Pass the extensions it depends on in <paramref name="installed"/>.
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

/// <summary>
/// Finds the packages an extension's build produces (<c>GeneratePackageOnBuild</c> or <c>dotnet pack</c>).
/// </summary>
public static class DotFoundryPackages
{
    /// <summary>
    /// The most recent <c>.nupkg</c> of extension <paramref name="id"/> (the package id, lowercase) in a
    /// <c>bin/&lt;configuration&gt;</c> folder of the repository: searches upwards from the test folder.
    /// </summary>
    public static string Built(string id)
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Name ?? "Debug";   // bin/<configuration>/net10.0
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
