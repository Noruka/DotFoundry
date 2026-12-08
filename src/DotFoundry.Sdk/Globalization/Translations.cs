using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace DotFoundry.Globalization;

/// <summary>
/// Translations: the English text in code (a <c>[Caption]</c>, a help text, a message) is the key, and each assembly
/// ships its translations as embedded resources <c>Translations/{name}.{language}.json</c>, a flat object
/// <c>{ "English text": "translation" }</c>. The language is the user's UI language
/// (<see cref="CultureInfo.CurrentUICulture"/>, which the platform sets per circuit); untranslated text stays in English.
/// </summary>
public static class Translations
{
    /// <summary>The UI languages the platform ships; English is the language of the code.</summary>
    public static readonly IReadOnlyList<string> PlatformLanguages = ["en", "es"];

    private static readonly ConditionalWeakTable<Assembly, Catalog> ByAssembly = new();
    /// <summary>
    /// Everything the host loaded, by language: what an assembly does not translate is looked up in the others (a part from
    /// another extension, a common text).
    /// </summary>
    private static readonly ConcurrentDictionary<string, ConcurrentDictionary<string, string>> Merged = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The same for the packages installed at runtime, per environment: a package's texts never translate what another
    /// environment shows.
    /// </summary>
    private static readonly ConcurrentDictionary<string, ConcurrentDictionary<string, ConcurrentDictionary<string, string>>> MergedByScope = new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConditionalWeakTable<Assembly, string> Scopes = new();

    /// <summary>
    /// Says which environment a package assembly belongs to, before its texts are read. A package assembly without a scope
    /// (one being validated) is only used for its own texts.
    /// </summary>
    internal static void Scope(Assembly assembly, string scope) => Scopes.AddOrUpdate(assembly, scope);

    private static ConcurrentDictionary<string, ConcurrentDictionary<string, string>>? MergedFor(Assembly? assembly)
    {
        if (assembly is null || !assembly.IsCollectible) return Merged;
        return Scopes.TryGetValue(assembly, out var scope) ? MergedByScope.GetOrAdd(scope, _ => new(StringComparer.OrdinalIgnoreCase)) : null;
    }

    /// <summary>
    /// Translates a message of the calling code and formats the arguments with the user's regional settings:
    /// <c>throw new PlatformException(T("The account {0} is blocked.", No))</c> with <c>using static DotFoundry.Globalization.Translations;</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string T(string text, params object?[] arguments)
        => Format(Of(Assembly.GetCallingAssembly(), text), arguments);

    /// <summary>The text in the UI language, looking first in the given assembly and then in everything loaded.</summary>
    public static string Of(Assembly? assembly, string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        var language = Language;
        if (language == "en") return text;
        if (assembly is not null && Load(assembly).Find(language, text) is { } own) return own;
        if (assembly is not null && assembly.IsCollectible && MergedFor(assembly) is { } scoped
            && scoped.TryGetValue(language, out var environment) && environment.TryGetValue(text, out var inEnvironment))
            return inEnvironment;
        return Merged.TryGetValue(language, out var all) && all.TryGetValue(text, out var found) ? found : text;
    }

    /// <summary>The text in the UI language, looking in everything loaded.</summary>
    public static string Of(string? text) => Of(null, text);

    /// <summary>The UI language as two letters (<c>en</c> for the invariant culture).</summary>
    public static string Language
    {
        get
        {
            var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return language is "iv" or "" ? "en" : language;
        }
    }

    /// <summary>With arguments, formats them with the regional settings; without them, returns the text as is (it may contain braces).</summary>
    public static string Format(string text, params object?[] arguments)
        => arguments is { Length: > 0 } ? string.Format(CultureInfo.CurrentCulture, text, arguments) : text;

    /// <summary>
    /// For its lifetime, the invariant culture and English texts: what travels in an address (query filters) is written
    /// and read the same way for every user, whatever their language or region.
    /// </summary>
    public static IDisposable Neutral()
    {
        var (culture, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        return new Restore(() => (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, ui));
    }

    /// <summary>
    /// For its lifetime, texts, dates and numbers in <paramref name="culture"/>: for writing an email in the recipient's
    /// language (<c>IEmail.CultureOfAsync</c>) rather than the sender's.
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
    /// Reads an assembly's embedded translations (once) and adds them to the set. The platform calls it when loading
    /// each extension; it also loads on its own the first time one of its texts is looked up.
    /// </summary>
    public static Catalog Load(Assembly assembly) => ByAssembly.GetValue(assembly, Read);

    /// <summary>An assembly's translations, by language.</summary>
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
        if (MergedFor(assembly) is { } shared)
            foreach (var (language, texts) in languages)
            {
                var merged = shared.GetOrAdd(language, _ => new ConcurrentDictionary<string, string>(StringComparer.Ordinal));
                foreach (var (source, translated) in texts) merged.TryAdd(source, translated);
            }
        return new Catalog(languages.ToDictionary(l => l.Key, l => (IReadOnlyDictionary<string, string>)l.Value, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A translations resource: <c>Translations/Name.es.json</c> (with <c>LogicalName</c>) or
    /// <c>Namespace.Translations.Name.es.json</c> (MSBuild's default name). The language is what comes before <c>.json</c>.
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

    /// <summary>An assembly's translations: language → (English text → translation).</summary>
    public sealed class Catalog(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> languages)
    {
        public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Languages { get; } = languages;

        internal string? Find(string language, string text)
            => Languages.TryGetValue(language, out var texts) && texts.TryGetValue(text, out var found) ? found : null;
    }
}
