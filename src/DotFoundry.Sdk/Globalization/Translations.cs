using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace DotFoundry.Globalization;

/// <summary>
/// Traducciones (punto 17, 15/10/2026): el texto en inglés del código
/// (un <c>[Caption]</c>, una ayuda, un mensaje) es la clave, y cada ensamblado trae sus traducciones como recursos
/// incrustados <c>Translations/{nombre}.{idioma}.json</c>, un objeto plano <c>{ "texto en inglés": "traducción" }</c>.
/// El idioma es el de la interfaz del usuario (<see cref="CultureInfo.CurrentUICulture"/>, que la plataforma fija por
/// circuito); lo que no está traducido sale en inglés.
/// </summary>
public static class Translations
{
    /// <summary>Los idiomas de la interfaz que trae la plataforma; el inglés es el del código.</summary>
    public static readonly IReadOnlyList<string> PlatformLanguages = ["en", "es"];

    private static readonly ConditionalWeakTable<Assembly, Catalog> ByAssembly = new();
    /// <summary>Todo lo cargado, por idioma: lo que un ensamblado no traduce se busca en los demás (una parte de otra extensión, un texto común).</summary>
    private static readonly ConcurrentDictionary<string, ConcurrentDictionary<string, string>> Merged = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Traduce un mensaje del código que llama y le pone los argumentos con el formato regional del usuario:
    /// <c>throw new PlatformException(T("The account {0} is blocked.", No))</c> con <c>using static DotFoundry.Globalization.Translations;</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string T(string text, params object?[] arguments)
        => Format(Of(Assembly.GetCallingAssembly(), text), arguments);

    /// <summary>El texto en el idioma de la interfaz, buscando primero en el ensamblado indicado y después en todo lo cargado.</summary>
    public static string Of(Assembly? assembly, string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        var language = Language;
        if (language == "en") return text;
        if (assembly is not null && Load(assembly).Find(language, text) is { } own) return own;
        return Merged.TryGetValue(language, out var all) && all.TryGetValue(text, out var found) ? found : text;
    }

    /// <summary>El texto en el idioma de la interfaz, buscando en todo lo cargado.</summary>
    public static string Of(string? text) => Of(null, text);

    /// <summary>El idioma de la interfaz en dos letras (<c>en</c> para la cultura invariable).</summary>
    public static string Language
    {
        get
        {
            var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return language is "iv" or "" ? "en" : language;
        }
    }

    /// <summary>Con argumentos, los pone con el formato regional; sin ellos, el texto tal cual (puede llevar llaves).</summary>
    public static string Format(string text, params object?[] arguments)
        => arguments is { Length: > 0 } ? string.Format(CultureInfo.CurrentCulture, text, arguments) : text;

    /// <summary>
    /// Mientras dure, la cultura invariable y textos en inglés: lo que viaja en una dirección (filtros de la query) se
    /// escribe y se lee igual para todos los usuarios, sea cual sea su idioma o región.
    /// </summary>
    public static IDisposable Neutral()
    {
        var (culture, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        return new Restore(() => (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, ui));
    }

    /// <summary>
    /// Mientras dure, textos, fechas y números en <paramref name="culture"/> (03/12/2026): para escribir un correo en el idioma
    /// de su destinatario (<c>IEmail.CultureOfAsync</c>) y no en el de quien lo encola.
    /// </summary>
    public static IDisposable Use(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        var (current, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        return new Restore(() => (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (current, ui));
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    /// <summary>
    /// Lee (una vez) las traducciones incrustadas de un ensamblado y las suma al conjunto. La plataforma lo llama al cargar
    /// cada extensión; también se carga solo la primera vez que se busca un texto suyo.
    /// </summary>
    public static Catalog Load(Assembly assembly) => ByAssembly.GetValue(assembly, Read);

    /// <summary>Las traducciones de un ensamblado, por idioma.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Of(Assembly assembly) => Load(assembly).Languages;

    private static Catalog Read(Assembly assembly)
    {
        var languages = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        if (!assembly.IsDynamic)
        {
            foreach (var name in assembly.GetManifestResourceNames())
            {
                if (!IsTranslation(name, out var language)) continue;
                using var stream = assembly.GetManifestResourceStream(name);
                if (stream is null) continue;
                var texts = JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
                if (!languages.TryGetValue(language, out var target)) languages[language] = target = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (source, translated) in texts)
                    if (!string.IsNullOrEmpty(translated)) target[source] = translated;
            }
        }
        foreach (var (language, texts) in languages)
        {
            var merged = Merged.GetOrAdd(language, _ => new ConcurrentDictionary<string, string>(StringComparer.Ordinal));
            foreach (var (source, translated) in texts) merged.TryAdd(source, translated);
        }
        return new Catalog(languages.ToDictionary(l => l.Key, l => (IReadOnlyDictionary<string, string>)l.Value, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Un recurso de traducciones: <c>Translations/Nombre.es.json</c> (con <c>LogicalName</c>) o
    /// <c>Espacio.Translations.Nombre.es.json</c> (el nombre por defecto de MSBuild). El idioma es lo que va antes de <c>.json</c>.
    /// </summary>
    public static bool IsTranslation(string resource, out string language)
    {
        language = string.Empty;
        if (!resource.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return false;
        if (!resource.StartsWith("Translations/", StringComparison.Ordinal) && !resource.Contains(".Translations.", StringComparison.Ordinal)) return false;
        var bare = resource[..^".json".Length];
        var dot = bare.LastIndexOf('.');
        if (dot < 0) return false;
        language = bare[(dot + 1)..];
        return language.Length == 2;
    }

    /// <summary>Las traducciones de un ensamblado: idioma → (texto en inglés → traducción).</summary>
    public sealed class Catalog(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> languages)
    {
        public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Languages { get; } = languages;

        internal string? Find(string language, string text)
            => Languages.TryGetValue(language, out var texts) && texts.TryGetValue(text, out var found) ? found : null;
    }
}
