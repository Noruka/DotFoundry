using System.Reflection;
using System.Runtime.Loader;
using DotFoundry.Extensions;

namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// Contexto de carga de una extensión instalada en caliente. Los ensamblados de la plataforma que el host ya tiene
/// (<c>DotFoundry.Sdk</c>, la BCL, EF Core…) se comparten, para que <c>TableEntity</c> sea el mismo tipo en los dos
/// lados; lo demás se carga del paquete. Es recolectable, aunque en el MVP una extensión desinstalada se descarga del modelo
/// y no de la memoria hasta el siguiente arranque (EF Core conserva referencias a sus tipos).
/// <para>
/// Un ensamblado de extensión (con <c>[assembly: Extension]</c>) nunca se comparte por nombre con el contexto por defecto:
/// el host referencia las muestras y otras extensiones compiladas con él aunque no las cargue, así que su ensamblado puede
/// estar ahí sin formar parte del modelo. <paramref name="installedNow"/> son los ensamblados de las extensiones del modelo:
/// una extensión que depende de otra (una relación con una de sus tablas) resuelve ahí ese ensamblado, el mismo que ya está
/// en el modelo, salvo el de <paramref name="extensionId"/>, que es la versión que el paquete sustituye.
/// </para>
/// </summary>
public sealed class ExtensionLoadContext(string name, string extensionId, IReadOnlyDictionary<string, byte[]> assemblies, Func<IReadOnlyList<Assembly>>? installedNow)
    : AssemblyLoadContext(name, isCollectible: true)
{
    /// <summary>Con los ensamblados instalados de este momento (validar un paquete).</summary>
    public ExtensionLoadContext(string name, string extensionId, IReadOnlyDictionary<string, byte[]> assemblies, IReadOnlyList<Assembly>? installed = null)
        : this(name, extensionId, assemblies, installed is null ? null : () => installed) { }

    /// <summary>
    /// Los instalados se leen al resolver, no al crear el contexto (03/12/2026): al arrancar, los paquetes se cargan por
    /// fecha de instalación, y una dependencia reinstalada después que quien la usa aún no estaba cargada al crear su contexto.
    /// </summary>
    private IReadOnlyList<Assembly>? installed => installedNow?.Invoke();

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        var simple = assemblyName.Name ?? string.Empty;
        if (IsShared(simple))
            return null; // lo resuelve el contexto por defecto: el mismo ensamblado que usa el host
        if (installed?.FirstOrDefault(a => SameName(a, simple) && !string.Equals(ExtensionIdOf(a), extensionId, StringComparison.OrdinalIgnoreCase)) is { } other)
            return other;
        return assemblies.TryGetValue(simple, out var bytes) ? LoadFromStream(new MemoryStream(bytes)) : null;
    }

    /// <summary>
    /// Carga los ensamblados del paquete y devuelve el que lleva <c>[assembly: Extension]</c>. Antes de cargar nada pasa
    /// <see cref="AssemblyInspector"/> (03/12/2026): un paquete que usa una API prohibida no llega a cargarse (<c>DF0121</c>).
    /// </summary>
    public Assembly LoadExtension()
    {
        var forbidden = AssemblyInspector.Inspect(assemblies, shared: IsShared);
        if (forbidden.Count > 0)
            throw new PackageFormatException(string.Join(" ", forbidden.Select(f => f.ToString())));
        Assembly? extension = null;
        foreach (var (simple, _) in assemblies)
        {
            if (IsShared(simple))
                continue;
            var assembly = LoadFromAssemblyName(new AssemblyName(simple));
            // Un ensamblado de otra extensión ya instalada que el paquete también lleva dentro: se usa el instalado.
            if (assembly.GetCustomAttribute<ExtensionAttribute>() is not { } attribute
                || (GetLoadContext(assembly) != this && !string.Equals(attribute.Id, extensionId, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (extension is not null)
                throw new PackageFormatException($"The package has two extension assemblies: '{extension.GetName().Name}' and '{simple}'.");
            extension = assembly;
        }
        return extension ?? throw new PackageFormatException("No assembly in the package declares [assembly: Extension(...)].");
    }

    /// <summary>Un ensamblado de la plataforma que el host ya cargó; los de extensión no cuentan.</summary>
    internal static bool IsShared(string simple) =>
        Default.Assemblies.Any(a => SameName(a, simple) && ExtensionIdOf(a) is null);

    private static bool SameName(Assembly assembly, string simple) =>
        string.Equals(assembly.GetName().Name, simple, StringComparison.OrdinalIgnoreCase);

    private static string? ExtensionIdOf(Assembly assembly) => assembly.GetCustomAttribute<ExtensionAttribute>()?.Id;
}
