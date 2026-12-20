using DotFoundry.Data;
using System.Reflection;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Extensions.Symbols;

namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// The result of validating a package: whether it can be installed and the line-by-line report. <see cref="Libraries"/>
/// lists the bundled libraries that use APIs outside the allow-list and wait for staff consent: a package with only those
/// findings is not valid yet but can become valid once staff consents (<see cref="NeedsConsent"/>).
/// </summary>
public sealed record ExtensionValidation(bool IsValid, PackageManifest? Manifest, string? ExtensionId, string? Name, IReadOnlyList<string> Messages)
{
    public string Report => string.Join(Environment.NewLine, Messages);

    public IReadOnlyList<LibraryFindings> Libraries { get; init; } = [];

    public bool NeedsConsent => !IsValid && Libraries.Count > 0;
}

/// <summary>A library of a package that uses APIs outside the allow-list: what staff consents to, by name and hash.</summary>
public sealed record LibraryFindings(string Assembly, string Sha256, IReadOnlyList<string> Findings);

/// <summary>
/// Validates a <c>.nupkg</c> in this process, through Hangfire: package format, an assembly with
/// <c>[assembly: Extension]</c> whose id matches the package's, dependencies present, and metadata that compiles together
/// with what is already installed (no duplicate tables or types). Loads the package in a separate context that is
/// unloaded afterwards. <c>builtIn</c> are the ids of the extensions compiled with the host
/// (<see cref="PlatformOptions.Extensions"/>): a package cannot replace them.
/// </summary>
public sealed class ExtensionValidator(ExtensionApiPolicy? policy = null)
{
    private readonly ExtensionApiPolicy _policy = policy ?? ExtensionApiPolicy.Default;

    /// <summary>The API rules this validator applies.</summary>
    public ExtensionApiPolicy Policy => _policy;

    /// <summary>Validates without a schema plan (tests and tools without a database).</summary>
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

        // Platform code skips permission checks by id, so a package must never claim the platform's prefix.
        if (ExtensionLoadContext.IsReservedId(contents.Manifest.Id))
        {
            messages.Add($"ERR The extension id '{contents.Manifest.Id}' is reserved: ids starting with '{ExtensionLoadContext.ReservedIdPrefix}' belong to the platform. ({ExtensionSecurityErrors.ForbiddenApi})");
            return new ExtensionValidation(false, contents.Manifest, null, null, messages);
        }

        // Before loading anything: forbidden APIs (DF0121) and references the installed assemblies lack (DF0122).
        // No constructor or initializer of the package runs unless it passes.
        var findings = AssemblyInspector.Inspect(contents.Assemblies, TargetsFor(installed, contents.Manifest.Id), ExtensionLoadContext.IsShared, _policy, options.ConsentedLibraries);
        // Unrestricted instance: API findings are reported but do not block; platform internals and broken references still do.
        var blocking = findings.Where(f => f.Code != ExtensionSecurityErrors.ForbiddenApi || !_policy.Unrestricted || f.Internal).ToList();
        foreach (var warning in findings.Except(blocking))
            messages.Add("WARN " + warning + " (allowed: the instance is unrestricted)");
        if (blocking.Count > 0)
        {
            messages.AddRange(blocking.Select(f => (f.Consentable ? "CONSENT " : "ERR ") + f));
            var libraries = blocking.All(f => f.Consentable)
                ? blocking.GroupBy(f => f.Assembly, StringComparer.OrdinalIgnoreCase)
                    .Select(g => new LibraryFindings(g.Key, AssemblyInspector.Sha256(contents.Assemblies[g.Key]), [.. g.Select(f => f.Message)])).ToList()
                : [];
            if (libraries.Count > 0)
                messages.Add($"CONSENT {libraries.Count} bundled librar{(libraries.Count == 1 ? "y uses" : "ies use")} APIs outside the extension allow-list ({ExtensionSecurityErrors.LibraryConsentRequired}): platform staff can consent to them for this package version, or the package must change.");
            return new ExtensionValidation(false, contents.Manifest, null, null, messages) { Libraries = libraries };
        }
        if (options.ConsentedLibraries is { Count: > 0 } consented)
            messages.Add($"OK  Consented libraries: {string.Join(", ", consented.Keys.Order(StringComparer.OrdinalIgnoreCase))}.");
        messages.Add(findings.Count == 0
            ? "OK  Uses only the APIs an extension may use, and everything it calls exists in what is installed."
            : "OK  Everything it calls exists in what is installed.");
        messages.Add(contents.WithoutSymbols is { Count: > 0 } withoutSymbols
            ? $"WARN No symbols (PDB) for {string.Join(", ", withoutSymbols)}: it can be installed, but its code cannot be debugged and its errors have no line numbers. Build it with <DebugType>embedded</DebugType>. ({SymbolFeedErrors.MissingSymbols})"
            : "OK  Symbols (PDB) for every assembly: it can be debugged.");

        var context = new ExtensionLoadContext($"validate:{contents.Manifest.Id}:{Guid.NewGuid():N}", contents.Manifest.Id, contents.Assemblies, installed)
        {
            Symbols = contents.Symbols,
        };
        try
        {
            Assembly extension;
            try
            {
                extension = context.LoadExtension(_policy, options.ConsentedLibraries);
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
                // The package was built against a newer DotFoundry.Sdk than this platform's: it uses a type or member that does not
                // exist here. Reject it with the reason instead of leaving the error in the job.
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
    /// What a package's references resolve against: <c>DotFoundry.Sdk</c> and the assemblies of the environment's other
    /// extensions (not the version the package replaces), by simple name.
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

    /// <summary>What is missing, if the exception is about a type, member or assembly that could not be loaded.</summary>
    private static string? Missing(Exception ex) => ex switch
    {
        TypeLoadException type => $"the type '{type.TypeName}'",
        MissingMemberException member => $"a member it needs ({member.Message.TrimEnd('.')})",
        FileNotFoundException file => $"the assembly '{file.FileName}'",
        ReflectionTypeLoadException types => types.LoaderExceptions.OfType<Exception>().Select(Missing).FirstOrDefault(m => m is not null),
        TypeInitializationException or TargetInvocationException when ex.InnerException is { } inner => Missing(inner),
        _ => null,
    };

    private async Task<ExtensionValidation> CheckAsync(Assembly extension, PackageContents contents, IReadOnlyList<Assembly> installed,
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

        // Installed packages that depend on this one were bound to the outgoing version: reload them against the package, as
        // the install will, to check they still compile with the new version.
        foreach (var dependent in ExtensionGraph.DependentsOf(attribute.Id, others))
        {
            var dependentId = ExtensionGraph.IdOf(dependent)!;
            if (options.InstalledPackages?.TryGetValue(dependentId, out var image) != true)
                continue;
            try
            {
                // Whatever the installed extension calls in this one must still exist with the same signature.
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
                var reloaded = reload.LoadExtension(_policy, options.InstalledConsents?.GetValueOrDefault(dependentId));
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
            var types = model.Tables.Where(t => t.Extension.Id == attribute.Id).Select(t => t.ClrType.FullName + ".").ToList();
            foreach (var warning in model.Warnings.Where(w => w.Object is { } where && types.Any(where.StartsWith)))
                messages.Add($"WARN {warning.Code} {warning.Message}");
        }
        catch (MetadataException ex)
        {
            var dependents = ExtensionGraph.DependentsOf(attribute.Id, others).ToList();
            foreach (var error in ex.Errors)
                messages.Add(DependentOf(error, dependents) is { } dependentId
                    ? $"ERR The installed extension '{dependentId}' depends on it and would break: {error.Code} {error.Message}"
                    : $"ERR {error.Code} {error.Message}");
            valid = false;
        }

        // Sql computed fields: check their expression translates to SQL (DF0152) before a list fails on it.
        if (model is not null)
        {
            var untranslatable = DotFoundry.Data.Querying.ComputedChecks.Check(model, t => t.Extension.Id == attribute.Id);
            foreach (var error in untranslatable)
                messages.Add($"ERR {error}");
            valid &= untranslatable.Count == 0;
        }

        // An update with upgrade steps: the report says so (they run on install).
        var current = installed.FirstOrDefault(a => string.Equals(ExtensionGraph.IdOf(a), attribute.Id, StringComparison.OrdinalIgnoreCase));
        if (model is not null && current is not null)
            AddCompatibility(attribute.Id, current, extension, installed, model, messages);
        if (model is not null && current is not null && ExtensionVersion.Compare(extension.GetName().Version ?? new Version(0, 0), current.GetName().Version ?? new Version(0, 0)) > 0
            && model.Lifecycles.Any(l => l.Extension.Id == attribute.Id))
            messages.Add("OK  Its upgrade code (OnUpgrade, OnUpgradePerCompany) runs when it is installed.");

        // The schema plan: what the install would create, change or drop, without applying it.
        if (model is not null && valid && options.SchemaPlan is { } plan)
        {
            SchemaPlan? schema = null;
            try
            {
                schema = await plan(model, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Validation continues without a plan: the install performs the real sync and rejects destructive changes.
                messages.Add($"WARN Schema: the changes could not be computed ({ex.GetType().Name}: {ex.Message}); they are checked when it is installed.");
            }
            if (schema is not null)
                valid &= AddSchemaPlan(schema, messages);
        }

        return new ExtensionValidation(valid, contents.Manifest, attribute.Id, name, messages);
    }

    /// <summary>
    /// What the update changes against the installed version that can break extensions or clients that are not installed
    /// here (<see cref="ModelCompatibility"/>): warnings, because what is installed was already checked above, and
    /// <c>dotnet dotfoundry check</c> reports them as errors before the package is published.
    /// </summary>
    private static void AddCompatibility(string id, Assembly current, Assembly extension, IReadOnlyList<Assembly> installed, MetadataModel model, List<string> messages)
    {
        MetadataModel baseline;
        try
        {
            baseline = MetadataCompiler.Compile(installed);
        }
        catch (Exception ex) when (ex is MetadataException or TypeLoadException or FileLoadException or FileNotFoundException)
        {
            // What is installed already runs; if its model cannot be compiled again here, there is nothing to compare with.
            return;
        }
        if (baseline.Extensions.All(e => e.Id != id))
            return;
        var issues = ModelCompatibility.Compare(baseline, model, id);
        foreach (var issue in issues)
            messages.Add($"WARN {issue}");
        var from = current.GetName().Version ?? new Version(0, 0);
        var to = extension.GetName().Version ?? new Version(0, 0);
        if (issues.Any(i => !i.Data) && !ModelCompatibility.AllowsBreakingChanges(from, to))
            messages.Add($"WARN {CompatibilityErrors.VersionTooLow}: the changes above break what other extensions or API clients may use, and the version goes from {ExtensionVersion.Format(from)} to {ExtensionVersion.Format(to)} without a new major version.");
    }

    /// <summary>The installed dependent that declares the object of a model error, if any.</summary>
    private static string? DependentOf(MetadataError error, IReadOnlyList<Assembly> dependents)
    {
        if (error.Object is not { } where)
            return null;
        foreach (var dependent in dependents)
        {
            Type[] types;
            try { types = dependent.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = [.. e.Types.Where(t => t is not null)!]; }
            if (types.Any(t => t.FullName is { } name && (where == name || where.StartsWith(name + ".", StringComparison.Ordinal) || where.StartsWith(name + "+", StringComparison.Ordinal))))
                return ExtensionGraph.IdOf(dependent);
        }
        return null;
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
    /// An extension's version rules against what is installed: the package version matches the assembly's, each dependency
    /// is present with the minimum version it requires, there is no downgrade, and installed dependents still get the
    /// version they need. Writes one line per check; both validation and install use it (what is installed can change
    /// between them).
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
            // A malformed dependency is reported by the compiler (DF0290) further down.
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

            // Installed extensions that depend on this one must still get the version they require.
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

/// <summary>What validation needs from the environment besides the installed assemblies.</summary>
public sealed record ExtensionValidationOptions
{
    /// <summary>Ids of the extensions compiled with the host: a package cannot replace them.</summary>
    public IReadOnlyCollection<string>? BuiltIn { get; init; }

    /// <summary>The <c>.nupkg</c> of each extension installed as a package, by id: dependents of the one being validated are reloaded with it.</summary>
    public IReadOnlyDictionary<string, byte[]>? InstalledPackages { get; init; }

    /// <summary>Computes the candidate model's schema plan against the environment database (without applying it).</summary>
    public Func<MetadataModel, CancellationToken, Task<SchemaPlan>>? SchemaPlan { get; init; }

    /// <summary>Libraries of this package staff consented to (assembly name → SHA-256).</summary>
    public IReadOnlyDictionary<string, string>? ConsentedLibraries { get; init; }

    /// <summary>The consented libraries of each installed package, by extension id (for dependents that are reloaded).</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? InstalledConsents { get; init; }
}
