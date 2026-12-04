using System.Reflection;
using DotFoundry.Extensions;

namespace DotFoundry.Runtime.Extensions;

/// <summary>El grafo de dependencias entre ensamblados de extensión (<see cref="ExtensionAttribute.Dependencies"/>).</summary>
public static class ExtensionGraph
{
    public static string? IdOf(Assembly assembly) => assembly.GetCustomAttribute<ExtensionAttribute>()?.Id;

    /// <summary>Las dependencias legibles de un ensamblado de extensión (las mal escritas las explica el compilador, DF0290).</summary>
    public static IEnumerable<ExtensionDependency> Dependencies(Assembly assembly)
    {
        var attribute = assembly.GetCustomAttribute<ExtensionAttribute>();
        foreach (var text in attribute?.Dependencies ?? [])
        {
            if (ExtensionDependency.TryParse(text, out var dependency, out _) && !string.Equals(dependency.Id, attribute!.Id, StringComparison.OrdinalIgnoreCase))
                yield return dependency;
        }
    }

    /// <summary>
    /// Los ensamblados de <paramref name="assemblies"/> que dependen de <paramref name="extensionId"/>, directa o indirectamente,
    /// en orden de dependencias entre ellos: cada uno después de los suyos (para volver a cargarlos en ese orden).
    /// </summary>
    public static List<Assembly> DependentsOf(string extensionId, IEnumerable<Assembly> assemblies)
    {
        var all = assemblies.ToList();
        var found = new List<Assembly>();
        var pending = new Queue<string>([extensionId]);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { extensionId };
        while (pending.TryDequeue(out var id))
        {
            foreach (var assembly in all.Where(a => Dependencies(a).Any(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))))
            {
                var dependentId = IdOf(assembly);
                if (dependentId is null || !seen.Add(dependentId)) continue;
                found.Add(assembly);
                pending.Enqueue(dependentId);
            }
        }

        var ordered = new List<Assembly>();
        while (found.Count > 0)
        {
            var ready = found.FirstOrDefault(a => Dependencies(a).All(d => !found.Any(o => o != a && string.Equals(IdOf(o), d.Id, StringComparison.OrdinalIgnoreCase))))
                ?? found[0]; // un ciclo: lo explica el compilador (DF0292)
            found.Remove(ready);
            ordered.Add(ready);
        }
        return ordered;
    }
}
