using System.Reflection;
using System.Runtime.Loader;
using DotFoundry.Extensions;

namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// Load context for an extension installed at runtime. Platform assemblies the host already has (<c>DotFoundry.Sdk</c>,
/// the BCL, EF Core…) are shared, so <c>TableEntity</c> is the same type on both sides; everything else is loaded from the
/// package. It is collectible, but an uninstalled extension is only removed from the model, not from memory, until the
/// next restart (EF Core keeps references to its types).
/// <para>
/// An extension assembly (with <c>[assembly: Extension]</c>) is never shared by name with the default context: the host
/// references the samples and other extensions compiled with it even when it does not load them, so their assembly can
/// be present without being part of the model. <paramref name="installedNow"/> are the assemblies of the model's
/// extensions: an extension that depends on another (a relation to one of its tables) resolves that assembly there, the
/// same one already in the model, except for <paramref name="extensionId"/>, which is the version the package replaces.
/// </para>
/// </summary>
public sealed class ExtensionLoadContext(string name, string extensionId, IReadOnlyDictionary<string, byte[]> assemblies, Func<IReadOnlyList<Assembly>>? installedNow)
    : AssemblyLoadContext(name, isCollectible: true)
{
    /// <summary>With the assemblies installed at this moment (validating a package).</summary>
    public ExtensionLoadContext(string name, string extensionId, IReadOnlyDictionary<string, byte[]> assemblies, IReadOnlyList<Assembly>? installed = null)
        : this(name, extensionId, assemblies, installed is null ? null : () => installed) { }

    /// <summary>
    /// The installed assemblies are read on resolve, not when the context is created: at startup packages load in install
    /// date order, and a dependency reinstalled after its dependent was not loaded yet when the dependent's context was created.
    /// </summary>
    private IReadOnlyList<Assembly>? installed => installedNow?.Invoke();

    /// <summary>The package's separate PDB files by assembly name: loaded with their assembly so stack traces carry lines.</summary>
    public IReadOnlyDictionary<string, byte[]>? Symbols { get; init; }

    /// <summary>
    /// Whether <see cref="LoadExtension"/> instruments the package for session debugging
    /// (<see cref="Debugging.PackageInstrumenter"/>) after the API scan accepts it.
    /// </summary>
    public bool Instrument { get; init; }

    /// <summary>What instrumenting did, when <see cref="Instrument"/> is set.</summary>
    public Debugging.PackageInstrumenter.Result? Instrumentation { get; private set; }

    private IReadOnlyDictionary<string, byte[]> _assemblies = assemblies;

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        var simple = assemblyName.Name ?? string.Empty;
        if (IsShared(simple))
            return null; // resolved by the default context: the same assembly the host uses
        if (installed?.FirstOrDefault(a => SameName(a, simple) && !string.Equals(ExtensionIdOf(a), extensionId, StringComparison.OrdinalIgnoreCase)) is { } other)
            return other;
        if (!_assemblies.TryGetValue(simple, out var bytes))
            return null;
        // An instrumented assembly comes with the PDB written for it.
        var symbols = Instrumentation?.Symbols.ContainsKey(simple) == true ? Instrumentation.Symbols : Symbols;
        return symbols is not null && symbols.TryGetValue(simple, out var pdb)
            ? LoadFromStream(new MemoryStream(bytes), new MemoryStream(pdb))
            : LoadFromStream(new MemoryStream(bytes));
    }

    /// <summary>
    /// Loads the package's assemblies and returns the one carrying <c>[assembly: Extension]</c>. Before loading anything it
    /// runs <see cref="AssemblyInspector"/>: a package that uses an API outside <paramref name="policy"/> is never loaded
    /// (<c>DF0121</c>), unless the instance is unrestricted or staff consented to that library (<paramref name="consented"/>,
    /// name → SHA-256). References to platform internals are refused in every case.
    /// </summary>
    public Assembly LoadExtension(ExtensionApiPolicy? policy = null, IReadOnlyDictionary<string, string>? consented = null)
    {
        policy ??= ExtensionApiPolicy.Default;
        var forbidden = AssemblyInspector.Inspect(_assemblies, shared: IsShared, policy: policy, consented: consented)
            .Where(f => f.Code != ExtensionSecurityErrors.ForbiddenApi || !policy.Unrestricted || f.Internal).ToList();
        if (forbidden.Count > 0)
            throw new PackageFormatException(string.Join(" ", forbidden.Select(f => f.ToString())));
        if (Instrument)
        {
            Instrumentation = Debugging.PackageInstrumenter.Instrument(_assemblies, Symbols, IsShared, extensionId);
            _assemblies = Instrumentation.Assemblies;
        }
        Assembly? extension = null;
        foreach (var (simple, _) in _assemblies)
        {
            if (IsShared(simple))
                continue;
            var assembly = LoadFromAssemblyName(new AssemblyName(simple));
            // An assembly of another installed extension that the package also bundles: the installed one is used.
            if (assembly.GetCustomAttribute<ExtensionAttribute>() is not { } attribute
                || (GetLoadContext(assembly) != this && !string.Equals(attribute.Id, extensionId, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (extension is not null)
                throw new PackageFormatException($"The package has two extension assemblies: '{extension.GetName().Name}' and '{simple}'.");
            if (IsReservedId(attribute.Id))
                throw new PackageFormatException($"The extension id '{attribute.Id}' is reserved: ids starting with '{ReservedIdPrefix}' belong to the platform. ({ExtensionSecurityErrors.ForbiddenApi})");
            extension = assembly;
        }
        return extension ?? throw new PackageFormatException("No assembly in the package declares [assembly: Extension(...)].");
    }

    /// <summary>Prefix of the platform's own extension ids, which the platform trusts as its own (no permission checks on their tables).</summary>
    public const string ReservedIdPrefix = "dotfoundry.";

    /// <summary>Whether a package cannot use this extension id.</summary>
    public static bool IsReservedId(string id) => id.StartsWith(ReservedIdPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>A platform assembly the host already loaded; extension assemblies do not count.</summary>
    internal static bool IsShared(string simple) =>
        Default.Assemblies.Any(a => SameName(a, simple) && ExtensionIdOf(a) is null);

    private static bool SameName(Assembly assembly, string simple) =>
        string.Equals(assembly.GetName().Name, simple, StringComparison.OrdinalIgnoreCase);

    private static string? ExtensionIdOf(Assembly assembly) => assembly.GetCustomAttribute<ExtensionAttribute>()?.Id;
}
