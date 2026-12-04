using DotFoundry.Data;
using System.Reflection;
using DotFoundry.Extensions;
using DotFoundry.Metadata;

namespace DotFoundry.Runtime.Extensions;

/// <summary>Resultado de validar un paquete: si se puede instalar y el informe línea a línea.</summary>
public sealed record ExtensionValidation(bool IsValid, PackageManifest? Manifest, string? ExtensionId, string? Name, IReadOnlyList<string> Messages)
{
    public string Report => string.Join(Environment.NewLine, Messages);
}

/// <summary>
/// Valida un <c>.nupkg</c> como lo haría el servicio de validación de AppSource, pero en este proceso y por Hangfire: formato
/// del paquete, un ensamblado con <c>[assembly: Extension]</c> cuyo id coincide con el del paquete, dependencias presentes y
/// metadatos que compilan junto con lo que ya está instalado (sin tablas ni tipos repetidos). Carga el paquete en un contexto
/// aparte que se descarga al terminar. <c>builtIn</c> son los ids de las extensiones compiladas con el host
/// (<see cref="PlatformOptions.Extensions"/>): esas no se pueden sustituir por un paquete.
/// </summary>
public sealed class ExtensionValidator
{
    /// <summary>Valida sin plan de esquema (pruebas y herramientas sin base de datos).</summary>
    public ExtensionValidation Validate(byte[] package, IReadOnlyList<Assembly> installed, IReadOnlyCollection<string>? builtIn = null)
        => ValidateAsync(package, installed, new ExtensionValidationOptions { BuiltIn = builtIn }).GetAwaiter().GetResult();

    public async Task<ExtensionValidation> ValidateAsync(byte[] package, IReadOnlyList<Assembly> installed, ExtensionValidationOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new ExtensionValidationOptions();
        var contexts = new List<ExtensionLoadContext>();
        var messages = new List<string>();
        PackageContents contents;
        try
        {
            contents = ExtensionPackageReader.Read(package);
            messages.Add($"OK  Package {contents.Manifest.Id} {contents.Manifest.Version} with {contents.Assemblies.Count} assembl{(contents.Assemblies.Count == 1 ? "y" : "ies")} for {ExtensionPackageReader.TargetFramework}.");
        }
        catch (PackageFormatException ex)
        {
            messages.Add("ERR " + ex.Message);
            return new ExtensionValidation(false, null, null, null, messages);
        }

        // Antes de cargar nada (03/12/2026): API prohibidas (DF0121) y referencias que lo instalado no tiene (DF0122).
        // Ningún constructor ni inicializador del paquete corre si no pasa.
        var findings = AssemblyInspector.Inspect(contents.Assemblies, TargetsFor(installed, contents.Manifest.Id), ExtensionLoadContext.IsShared);
        if (findings.Count > 0)
        {
            messages.AddRange(findings.Select(f => "ERR " + f));
            return new ExtensionValidation(false, contents.Manifest, null, null, messages);
        }
        messages.Add("OK  Uses only the APIs an extension may use, and everything it calls exists in what is installed.");

        var context = new ExtensionLoadContext($"validate:{contents.Manifest.Id}:{Guid.NewGuid():N}", contents.Manifest.Id, contents.Assemblies, installed);
        try
        {
            Assembly extension;
            try
            {
                extension = context.LoadExtension();
            }
            catch (Exception ex) when (ex is PackageFormatException or BadImageFormatException or FileLoadException)
            {
                messages.Add("ERR " + ex.Message);
                return new ExtensionValidation(false, contents.Manifest, null, null, messages);
            }

            try
            {
                return await CheckAsync(extension, contents, installed, options, contexts, messages, cancellationToken);
            }
            catch (Exception ex) when (Missing(ex) is { } missing)
            {
                // El paquete se compiló contra un DotFoundry.Sdk más nuevo que el de esta plataforma: usa un tipo o un
                // miembro que aquí no existe. Se rechaza con el motivo en lugar de dejar el error en el job.
                messages.Add($"ERR The extension uses {missing}, which this platform's DotFoundry.Sdk does not have: it was built for a newer DotFoundry. Update the platform before installing it.");
                return new ExtensionValidation(false, contents.Manifest, null, null, messages);
            }
        }
        finally
        {
            foreach (var dependent in contexts)
                dependent.Unload();
            context.Unload();
        }
    }

    /// <summary>
    /// Contra qué se resuelven las referencias de un paquete: <c>DotFoundry.Sdk</c> y los ensamblados de las demás
    /// extensiones del entorno (no la versión que el paquete sustituye), por nombre simple.
    /// </summary>
    internal static IReadOnlyDictionary<string, Assembly> TargetsFor(IEnumerable<Assembly> installed, string extensionId)
    {
        var targets = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase)
        {
            [typeof(ExtensionAttribute).Assembly.GetName().Name!] = typeof(ExtensionAttribute).Assembly,
        };
        foreach (var assembly in installed)
        {
            if (assembly.GetCustomAttribute<ExtensionAttribute>() is not { } attribute || string.Equals(attribute.Id, extensionId, StringComparison.OrdinalIgnoreCase))
                continue;
            targets.TryAdd(assembly.GetName().Name!, assembly);
        }
        return targets;
    }

    /// <summary>Lo que falta, si la excepción es la de un tipo, un miembro o un ensamblado que no se pudo cargar.</summary>
    private static string? Missing(Exception ex) => ex switch
    {
        TypeLoadException type => $"the type '{type.TypeName}'",
        MissingMemberException member => $"a member it needs ({member.Message.TrimEnd('.')})",
        FileNotFoundException file => $"the assembly '{file.FileName}'",
        ReflectionTypeLoadException types => types.LoaderExceptions.OfType<Exception>().Select(Missing).FirstOrDefault(m => m is not null),
        TypeInitializationException or TargetInvocationException when ex.InnerException is { } inner => Missing(inner),
        _ => null,
    };

    private static async Task<ExtensionValidation> CheckAsync(Assembly extension, PackageContents contents, IReadOnlyList<Assembly> installed,
        ExtensionValidationOptions options, List<ExtensionLoadContext> contexts, List<string> messages, CancellationToken cancellationToken)
    {
        var builtIn = options.BuiltIn;
        var attribute = extension.GetCustomAttribute<ExtensionAttribute>()!;
        var name = attribute.Name ?? attribute.Id;
        messages.Add($"OK  Assembly {extension.GetName().Name} declares extension '{attribute.Id}' ({name}).");

        var valid = true;
        if (!string.Equals(attribute.Id, contents.Manifest.Id, StringComparison.OrdinalIgnoreCase))
        {
            messages.Add($"ERR The package id '{contents.Manifest.Id}' must equal the extension id '{attribute.Id}'.");
            valid = false;
        }

        var referencesAbstractions = extension.GetReferencedAssemblies().Any(a => a.Name == typeof(ExtensionAttribute).Assembly.GetName().Name);
        messages.Add(referencesAbstractions ? "OK  References DotFoundry.Sdk." : "ERR The assembly does not reference DotFoundry.Sdk.");
        valid &= referencesAbstractions;

        if (builtIn?.Contains(attribute.Id, StringComparer.OrdinalIgnoreCase) == true)
        {
            messages.Add($"ERR The extension '{attribute.Id}' is compiled into the host; it cannot also be installed as a package. Remove it from the host and restart before installing the package.");
            valid = false;
        }
        else
            valid &= CheckVersions(extension, contents.Manifest.Version, installed, messages);

        var others = installed.Where(a => !string.Equals(a.GetCustomAttribute<ExtensionAttribute>()?.Id, attribute.Id, StringComparison.OrdinalIgnoreCase)).ToList();

        // Las instaladas como paquete que dependen de esta se enlazaron con la versión que sale: se cargan otra vez contra el
        // paquete, como hará la instalación, para comprobar que siguen compilando con la versión nueva.
        foreach (var dependent in ExtensionGraph.DependentsOf(attribute.Id, others))
        {
            var dependentId = ExtensionGraph.IdOf(dependent)!;
            if (options.InstalledPackages?.TryGetValue(dependentId, out var image) != true)
                continue;
            try
            {
                // Lo que la instalada llama de esta extensión tiene que seguir existiendo con la misma firma (hallazgo 7).
                var dependentAssemblies = ExtensionPackageReader.Read(image!).Assemblies;
                var broken = AssemblyInspector.Inspect(dependentAssemblies, TargetsFor([.. others.Where(o => o != dependent), extension], dependentId), ExtensionLoadContext.IsShared)
                    .Where(f => f.Code == ExtensionSecurityErrors.BrokenReference).ToList();
                if (broken.Count > 0)
                {
                    foreach (var finding in broken)
                        messages.Add($"ERR The installed extension '{dependentId}' depends on it and would break: {finding}");
                    valid = false;
                    continue;
                }
                var reload = new ExtensionLoadContext($"validate:{dependentId}:{Guid.NewGuid():N}", dependentId, dependentAssemblies,
                    [.. others.Where(o => o != dependent), extension]);
                contexts.Add(reload);
                var reloaded = reload.LoadExtension();
                others[others.IndexOf(dependent)] = reloaded;
                messages.Add($"OK  Reloads the installed extension '{dependentId}', which depends on it.");
            }
            catch (Exception ex) when (ex is PackageFormatException or BadImageFormatException or FileLoadException)
            {
                messages.Add($"ERR The installed extension '{dependentId}' depends on it and cannot be loaded with this version: {ex.Message}");
                valid = false;
            }
        }

        MetadataModel? model = null;
        try
        {
            model = MetadataCompiler.Compile([.. others, extension]);
            var own = model.Tables.Count(t => t.Extension.Id == attribute.Id);
            var pages = model.Pages.Count(p => p.Extension.Id == attribute.Id);
            messages.Add($"OK  Metadata compiled: {own} table(s), {pages} page(s).");
        }
        catch (MetadataException ex)
        {
            foreach (var error in ex.Errors)
                messages.Add($"ERR {error.Code} {error.Message}");
            valid = false;
        }

        // Los computed Sql: que su expresión se traduzca a SQL (DF0152), antes de que una lista falle con ella.
        if (model is not null)
        {
            var untranslatable = DotFoundry.Data.Querying.ComputedChecks.Check(model, t => t.Extension.Id == attribute.Id);
            foreach (var error in untranslatable)
                messages.Add($"ERR {error}");
            valid &= untranslatable.Count == 0;
        }

        // Una actualización con pasos de actualización: lo dice el informe (se ejecuta al instalar).
        var current = installed.FirstOrDefault(a => string.Equals(ExtensionGraph.IdOf(a), attribute.Id, StringComparison.OrdinalIgnoreCase));
        if (model is not null && current is not null && ExtensionVersion.Compare(extension.GetName().Version ?? new Version(0, 0), current.GetName().Version ?? new Version(0, 0)) > 0
            && model.Lifecycles.Any(l => l.Extension.Id == attribute.Id))
            messages.Add("OK  Its upgrade code (OnUpgrade, OnUpgradePerCompany) runs when it is installed.");

        // El plan de esquema (punto 5.2): lo que la instalación crearía, cambiaría o borraría, sin aplicarlo.
        if (model is not null && valid && options.SchemaPlan is { } plan)
        {
            SchemaPlan? schema = null;
            try
            {
                schema = await plan(model, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Sin plan la validación sigue: la instalación sincroniza de verdad y rechaza lo destructivo.
                messages.Add($"WARN Schema: the changes could not be computed ({ex.GetType().Name}: {ex.Message}); they are checked when it is installed.");
            }
            if (schema is not null)
                valid &= AddSchemaPlan(schema, messages);
        }

        return new ExtensionValidation(valid, contents.Manifest, attribute.Id, name, messages);
    }

    private static bool AddSchemaPlan(SchemaPlan plan, List<string> messages)
    {
        if (plan.IsEmpty)
            messages.Add("OK  Schema: no changes when installed.");
        else if (plan.Changes.Count > 0)
        {
            messages.Add($"OK  Schema: {plan.Changes.Count} change(s) when installed.");
            foreach (var change in plan.Changes)
                messages.Add($"      {change}");
        }
        foreach (var change in plan.Changes.Where(c => c.LosesData))
            messages.Add($"WARN Schema: {change.Description}.");
        foreach (var change in plan.Destructive)
            messages.Add($"ERR Schema: destructive change {change.Object}: {change.Description} Mark it [Obsoleted] and move the data in an upgrade step.");
        return plan.Destructive.Count == 0;
    }

    /// <summary>
    /// Las reglas de versión de una extensión frente a lo instalado (punto 5.1 del repaso): la versión del paquete es la del
    /// ensamblado, cada dependencia está con la versión mínima que pide, no se baja de versión y las instaladas que dependen
    /// de ella siguen teniendo la versión que necesitan. Escribe una línea por comprobación; las validación y la instalación
    /// la usan las dos (lo instalado puede cambiar entre una y otra).
    /// </summary>
    internal static bool CheckVersions(Assembly extension, string? packageVersionText, IReadOnlyList<Assembly> installed, List<string> messages)
    {
        var attribute = extension.GetCustomAttribute<ExtensionAttribute>()!;
        var valid = true;
        var version = extension.GetName().Version ?? new Version(0, 0);
        if (packageVersionText is not null && ExtensionVersion.TryParsePackage(packageVersionText, out var packageVersion, out _)
            && ExtensionVersion.Compare(packageVersion, version) != 0)
        {
            messages.Add($"ERR The package version {packageVersionText} must equal the assembly version {ExtensionVersion.Format(version)}: set <Version> in the project and build the package again.");
            valid = false;
        }

        var installedById = installed
            .Select(a => (Assembly: a, Attribute: a.GetCustomAttribute<ExtensionAttribute>()))
            .Where(a => a.Attribute is not null)
            .GroupBy(a => a.Attribute!.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Assembly, StringComparer.OrdinalIgnoreCase);
        foreach (var text in attribute.Dependencies)
        {
            // Una dependencia mal escrita la explica el compilador (DF0290) más abajo.
            if (!ExtensionDependency.TryParse(text, out var dependency, out _))
                continue;
            if (!installedById.TryGetValue(dependency.Id, out var present))
            {
                messages.Add($"ERR Dependency '{dependency.Id}' is not installed.");
                valid = false;
                continue;
            }
            var presentVersion = present.GetName().Version ?? new Version(0, 0);
            if (dependency.IsSatisfiedBy(presentVersion))
                messages.Add(dependency.MinVersion is null
                    ? $"OK  Dependency '{dependency.Id}' is installed ({ExtensionVersion.Format(presentVersion)})."
                    : $"OK  Dependency '{dependency.Id}' >= {ExtensionVersion.Format(dependency.MinVersion)} is installed ({ExtensionVersion.Format(presentVersion)}).");
            else
            {
                messages.Add($"ERR Dependency '{dependency.Id}' must be {ExtensionVersion.Format(dependency.MinVersion!)} or later; {ExtensionVersion.Format(presentVersion)} is installed. Install a newer version of it first.");
                valid = false;
            }
        }

        if (installedById.TryGetValue(attribute.Id, out var current))
        {
            var currentVersion = current.GetName().Version ?? new Version(0, 0);
            var comparison = ExtensionVersion.Compare(version, currentVersion);
            if (comparison < 0)
            {
                messages.Add($"ERR Version {ExtensionVersion.Format(version)} is lower than the installed {ExtensionVersion.Format(currentVersion)}: an extension never goes back to an older version. To undo a release, publish a higher version with the previous code.");
                valid = false;
            }
            else if (comparison == 0)
                messages.Add($"WARN Same version as the installed one ({ExtensionVersion.Format(version)}): it replaces it, but its upgrade code does not run. Raise the version to run it.");
            else
                messages.Add($"OK  Upgrades the installed version {ExtensionVersion.Format(currentVersion)} to {ExtensionVersion.Format(version)}.");

            // Las instaladas que dependen de esta tienen que seguir teniendo la versión que piden.
            foreach (var (id, dependent) in installedById.Where(i => !string.Equals(i.Key, attribute.Id, StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var need in ExtensionGraph.Dependencies(dependent).Where(d => string.Equals(d.Id, attribute.Id, StringComparison.OrdinalIgnoreCase) && !d.IsSatisfiedBy(version)))
                {
                    messages.Add($"ERR The installed extension '{id}' needs '{attribute.Id}' {ExtensionVersion.Format(need.MinVersion!)} or later.");
                    valid = false;
                }
            }
        }

        return valid;
    }
}

/// <summary>Lo que la validación necesita del entorno además de los ensamblados instalados.</summary>
public sealed record ExtensionValidationOptions
{
    /// <summary>Ids de las extensiones compiladas con el host: un paquete no las sustituye.</summary>
    public IReadOnlyCollection<string>? BuiltIn { get; init; }

    /// <summary>El <c>.nupkg</c> de cada extensión instalada como paquete, por id: las que dependen de la que se valida se cargan otra vez con ella.</summary>
    public IReadOnlyDictionary<string, byte[]>? InstalledPackages { get; init; }

    /// <summary>Calcula el plan de esquema del modelo candidato contra la base de datos del entorno (sin aplicarlo).</summary>
    public Func<MetadataModel, CancellationToken, Task<SchemaPlan>>? SchemaPlan { get; init; }
}
