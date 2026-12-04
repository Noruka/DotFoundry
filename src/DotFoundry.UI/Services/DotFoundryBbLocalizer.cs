using BlazorBlueprint.Components;
using DotFoundry.Globalization;

namespace DotFoundry.UI.Services;

/// <summary>
/// Blazor Blueprint components' own texts ("Loading…", "Previous", "No results found.") in the user's language:
/// the platform's translations (<see cref="Translations"/>), keyed by the Blueprint key (<c>DataGrid.Loading</c>) in
/// DotFoundry.UI's <c>Translations/blueprint.{language}.json</c>; anything missing falls back to English.
/// </summary>
public sealed class DotFoundryBbLocalizer : DefaultBbLocalizer
{
    private static readonly System.Reflection.Assembly Own = typeof(DotFoundryBbLocalizer).Assembly;

    public override string this[string key] => Find(key) ?? base[key];

    public override string this[string key, params object[] arguments]
        => Find(key) is { } text ? Translations.Format(text, arguments) : base[key, arguments];

    private static string? Find(string key)
    {
        if (Translations.Language == "en") return null;
        return Translations.Load(Own).Languages.TryGetValue(Translations.Language, out var texts) && texts.TryGetValue(key, out var text) ? text : null;
    }
}
