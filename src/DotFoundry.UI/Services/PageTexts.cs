using DotFoundry.Globalization;
using DotFoundry.Metadata;

namespace DotFoundry.UI;

/// <summary>
/// A page's layout texts (captions of groups, fields, parts and views, help texts, placeholders) in the user's
/// language: looked up in the page assembly's translations and, failing that, in everything loaded (a page extension
/// brings its own). Captions of tables, fields, pages and actions already come translated from the metadata
/// (<c>Caption</c>; <c>SourceCaption</c> is the one in code).
/// </summary>
public static class PageTexts
{
    public static string Text(this PageMetadata page, string text) => Translations.Of(page.ClrType.Assembly, text);

    public static string? TextOrNull(this PageMetadata page, string? text) => text is null ? null : Translations.Of(page.ClrType.Assembly, text);
}
