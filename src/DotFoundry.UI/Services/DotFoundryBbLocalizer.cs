using BlazorBlueprint.Components;
using DotFoundry.Globalization;

namespace DotFoundry.UI.Services;

/// <summary>
/// Los textos propios de los componentes de Blazor Blueprint («Loading…», «Previous», «No results found.») en el idioma del
/// usuario (punto 17): las mismas traducciones de la plataforma (<see cref="Translations"/>), con la clave de Blueprint
/// (<c>DataGrid.Loading</c>) en <c>Translations/blueprint.{idioma}.json</c> de DotFoundry.UI; lo que falta sale en inglés.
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
