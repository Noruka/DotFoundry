using System.Reflection;
using System.Runtime.Loader;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Extensions;

namespace DotFoundry.Cli;

/// <summary>
/// The check behind <c>dotnet dotfoundry check</c> (<see cref="CheckCommand"/>): compiles the model of a built extension with the same metadata
/// compiler as the platform, so it reports every model <c>DF</c> error, not only those the analyzer sees while compiling
/// C#. The other extensions in the assembly's folder (its dependencies) join the model; the platform does not. It also runs
/// package validation's API inspection: what the extension itself uses outside the allow-list is an error (<c>DF0121</c>),
/// and what a bundled library uses is a warning, because platform staff must consent to it at install (<c>DF0410</c>).
/// With a <see cref="BaselineOptions"/>, it then compares the model with the previous version (<see cref="BaselineCheck"/>).
/// Returns 0 with no errors and 1 otherwise.
/// </summary>
public static class ExtensionCheck
{
    /// <summary>The check without comparing with a previous version (what <c>publish</c> runs before sending a package to a sandbox).</summary>
    public static int Run(string path, TextWriter output, TextWriter error) => RunAsync(path, output, error, null).GetAwaiter().GetResult();

    public static async Task<int> RunAsync(string path, TextWriter output, TextWriter error, BaselineOptions? baseline, CancellationToken cancellationToken = default)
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

        // Extensions in the same folder are its dependencies (referenced projects are copied there on build).
        var dependencies = Directory.EnumerateFiles(folder, "*.dll")
            .Where(f => !string.Equals(f, full, StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(f).StartsWith("DotFoundry.", StringComparison.Ordinal))
            .Select(f => TryLoad(context, f))
            .Where(a => a?.GetCustomAttribute<DotFoundry.Extensions.ExtensionAttribute>() is not null)
            .Cast<Assembly>()
            .ToList();
        var apiErrors = InspectApis(folder, full, dependencies, output, error);
        MetadataModel model;
        try
        {
            model = MetadataCompiler.Compile([.. dependencies, extension]);
        }
        catch (MetadataException ex)
        {
            foreach (var problem in ex.Errors)
                error.WriteLine($"error {problem}");
            error.WriteLine(Texts.T("{0}: {1} model error(s).", Path.GetFileName(full), ex.Errors.Count));
            return 1;
        }
        output.WriteLine(Texts.T("{0}: the model compiles without errors ({1} tables, {2} pages).", Path.GetFileName(full), model.Tables.Count, model.Pages.Count));
        var result = apiErrors > 0 ? 1 : 0;
        if (baseline is { Disabled: false })
            result = Math.Max(result, await BaselineCheck.RunAsync(model, extension, dependencies, baseline, output, error, cancellationToken));
        return result;
    }

    /// <summary>
    /// Inspects the extension and the libraries next to it (not the platform, .NET or the extensions it depends on) as
    /// package validation does. Returns the number of errors.
    /// </summary>
    private static int InspectApis(string folder, string extensionPath, IReadOnlyList<Assembly> dependencies, TextWriter output, TextWriter error)
    {
        var dependencyNames = new HashSet<string>(dependencies.Select(d => d.GetName().Name!), StringComparer.OrdinalIgnoreCase);
        // The libraries the package would bundle: what the extension references, directly or through another library, and
        // finds next to it. Anything else in the folder (a test runner, the tool itself) is not part of the package.
        var images = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>([extensionPath]);
        while (pending.TryDequeue(out var path))
        {
            var image = File.ReadAllBytes(path);
            images[Path.GetFileNameWithoutExtension(path)] = image;
            using var pe = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(image));
            if (!pe.HasMetadata)
                continue;
            var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
            foreach (var handle in reader.AssemblyReferences)
            {
                var name = reader.GetString(reader.GetAssemblyReference(handle).Name);
                var file = Path.Combine(folder, name + ".dll");
                if (!images.ContainsKey(name) && !Platform(name) && !dependencyNames.Contains(name) && File.Exists(file) && !pending.Contains(file))
                    pending.Enqueue(file);
            }
        }
        // The extension itself may already be loaded by whoever runs the check (a test host): it is never "provided by the host".
        var extensionName = Path.GetFileNameWithoutExtension(extensionPath);
        var findings = AssemblyInspector.Inspect(images, shared: name => !string.Equals(name, extensionName, StringComparison.OrdinalIgnoreCase)
            && (Platform(name) || dependencyNames.Contains(name)));
        var errors = 0;
        foreach (var finding in findings)
        {
            if (finding.Consentable)
                output.WriteLine($"warning {ExtensionSecurityErrors.LibraryConsentRequired} {finding.Assembly}: {finding.Message} " + Texts.T("(platform staff must consent to this library when installing the package)"));
            else
            {
                error.WriteLine($"error {finding}");
                errors++;
            }
        }
        if (errors == 0)
            output.WriteLine(Texts.T("{0}: uses only the APIs an extension may use.", Path.GetFileName(extensionPath)));
        return errors;
    }

    /// <summary>Assemblies the platform provides: never inspected as part of the package.</summary>
    private static bool Platform(string name)
        => name.StartsWith("DotFoundry.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Microsoft.Extensions.", StringComparison.OrdinalIgnoreCase) || name is "netstandard" or "mscorlib"
            || AssemblyLoadContext.Default.Assemblies.Any(a => string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase));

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
    /// Loads assemblies from the extension's folder except DotFoundry.Sdk and the rest of the platform, which come from
    /// the tool, so the attributes are the same types the compiler reads.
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
