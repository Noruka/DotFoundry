using DotFoundry.Globalization;
using DotFoundry.Metadata;

namespace DotFoundry.UI;

/// <summary>
/// Los textos de la disposición de una página (captions de grupos, campos, partes y vistas, ayudas, marcadores) en el
/// idioma del usuario (punto 17): se buscan en las traducciones del ensamblado de la página y, si no, en todo lo cargado
/// (una extensión de página trae los suyos). Los captions de tablas, campos, páginas y acciones ya salen traducidos de los
/// metadatos (<c>Caption</c>; <c>SourceCaption</c> es el del código).
/// </summary>
public static class PageTexts
{
    public static string Text(this PageMetadata page, string text) => Translations.Of(page.ClrType.Assembly, text);

    public static string? TextOrNull(this PageMetadata page, string? text) => text is null ? null : Translations.Of(page.ClrType.Assembly, text);
}
