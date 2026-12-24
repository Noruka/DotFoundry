using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using DotFoundry.Extensions;

namespace DotFoundry.Metadata;

public static partial class MetadataCompiler
{
    /// <summary>
    /// Topological order by <see cref="ExtensionAttribute.Dependencies"/>; an assembly without the attribute or with an unknown
    /// dependency keeps its position (<see cref="ValidateDependencies"/> reports the missing one). A cycle is <c>DF0292</c>.
    /// </summary>
    private static List<Assembly> OrderByDependencies(List<Assembly> assemblies, List<MetadataError> errors)
    {
        var byId = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in assemblies)
        {
            var id = assembly.GetCustomAttribute<ExtensionAttribute>()?.Id;
            if (id is not null) byId.TryAdd(id, assembly);
        }
        var result = new List<Assembly>();
        var path = new List<Assembly>();
        var cycles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(Assembly assembly)
        {
            if (result.Contains(assembly)) return;
            var at = path.IndexOf(assembly);
            if (at >= 0)
            {
                var ids = path.Skip(at).Append(assembly).Select(a => a.GetCustomAttribute<ExtensionAttribute>()!.Id).ToList();
                // The same cycle is found from each of its members: report it once.
                if (cycles.Add(string.Join("|", ids.Skip(1).Order(StringComparer.OrdinalIgnoreCase))))
                    errors.Add(new(MetadataErrorCodes.DependencyCycle, $"The extensions depend on each other in a cycle: {string.Join(" -> ", ids)}. Move what they share to one of them or to a third extension.", ids[0]));
                return;
            }
            path.Add(assembly);
            foreach (var dependency in DependenciesOf(assembly))
            {
                if (byId.TryGetValue(dependency.Id, out var other)) Visit(other);
            }
            path.RemoveAt(path.Count - 1);
            result.Add(assembly);
        }
        foreach (var assembly in assemblies) Visit(assembly);
        return result;
    }

    /// <summary>The readable dependencies; <see cref="ReadExtension"/> reports malformed ones (<c>DF0290</c>).</summary>
    private static IEnumerable<ExtensionDependency> DependenciesOf(Assembly assembly)
    {
        var attribute = assembly.GetCustomAttribute<ExtensionAttribute>();
        foreach (var text in attribute?.Dependencies ?? [])
        {
            if (ExtensionDependency.TryParse(text, out var dependency, out _) && !string.Equals(dependency.Id, attribute!.Id, StringComparison.OrdinalIgnoreCase))
                yield return dependency;
        }
    }

    /// <summary>Each dependency is in the model with the minimum version it requires (<c>DF0291</c>).</summary>
    private static void ValidateDependencies(List<ExtensionMetadata> extensions, List<MetadataError> errors)
    {
        var byId = extensions.GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var extension in extensions)
        {
            foreach (var dependency in extension.Dependencies)
            {
                if (!byId.TryGetValue(dependency.Id, out var installed))
                    errors.Add(new(MetadataErrorCodes.MissingDependency, $"Extension '{extension.Id}' depends on '{dependency}', which is not installed.", extension.Id));
                else if (!dependency.IsSatisfiedBy(installed.Version))
                    errors.Add(new(MetadataErrorCodes.MissingDependency, $"Extension '{extension.Id}' needs '{dependency.Id}' {ExtensionVersion.Format(dependency.MinVersion!)} or later; {ExtensionVersion.Format(installed.Version)} is installed.", extension.Id));
            }
        }
    }

    private static ExtensionMetadata? ReadExtension(Assembly assembly, List<MetadataError> errors)
    {
        var attribute = assembly.GetCustomAttribute<ExtensionAttribute>();
        if (attribute is null)
        {
            if (TableTypes(assembly).Any() || TableExtensionTypes(assembly).Any() || PageTypes(assembly).Any())
                errors.Add(new(MetadataErrorCodes.AssemblyWithoutExtension, $"Assembly '{assembly.GetName().Name}' declares tables or pages but has no [assembly: Extension(...)].", assembly.GetName().Name));
            return null;
        }

        var schema = attribute.Schema ?? Identifiers.ToSnakeCase(attribute.Id);
        if (!Identifiers.IsValid(schema))
            errors.Add(new(MetadataErrorCodes.InvalidId, $"Schema '{schema}' of extension '{attribute.Id}' must be snake_case (^[a-z][a-z0-9_]*$).", attribute.Id));

        var dependencies = new List<ExtensionDependency>();
        foreach (var text in attribute.Dependencies)
        {
            if (!ExtensionDependency.TryParse(text, out var dependency, out var error))
                errors.Add(new(MetadataErrorCodes.InvalidDependency, error, attribute.Id));
            else if (string.Equals(dependency.Id, attribute.Id, StringComparison.OrdinalIgnoreCase))
                errors.Add(new(MetadataErrorCodes.InvalidDependency, $"Extension '{attribute.Id}' cannot depend on itself.", attribute.Id));
            else if (dependencies.Any(d => string.Equals(d.Id, dependency.Id, StringComparison.OrdinalIgnoreCase)))
                errors.Add(new(MetadataErrorCodes.InvalidDependency, $"Extension '{attribute.Id}' declares the dependency on '{dependency.Id}' twice.", attribute.Id));
            else
                dependencies.Add(dependency);
        }

        var telemetry = TelemetryEndpoint.Read(attribute.Telemetry, attribute.TelemetryHeaders, out var headers, out var telemetryError);
        if (telemetryError is not null)
            errors.Add(new(MetadataErrorCodes.InvalidTelemetryEndpoint, $"Extension '{attribute.Id}': {telemetryError}", attribute.Id));

        return new ExtensionMetadata(attribute.Id, attribute.Name ?? attribute.Id, schema, assembly.GetName().Version ?? new Version(0, 0), assembly, dependencies)
        {
            Icons = ExtensionIconReader.Read(assembly, attribute.Id, errors),
            Telemetry = telemetry,
            TelemetryHeaders = headers,
        };
    }

    private static string Fingerprint(IEnumerable<ExtensionMetadata> extensions)
    {
        // The same assembly loaded twice (uninstall and reinstall a package) has the same MVID but different
        // types; the fingerprint includes the loaded instance so EF Core does not reuse a model with the old types.
        var text = string.Join(";", extensions.Select(e => $"{e.Id}@{e.Version}:{e.Assembly.ManifestModule.ModuleVersionId:N}:{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(e.Assembly):x}"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }
}
