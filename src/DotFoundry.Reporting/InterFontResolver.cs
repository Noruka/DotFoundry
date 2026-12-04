using PdfSharp.Fonts;

namespace DotFoundry.Reporting;

/// <summary>
/// Las fuentes de los PDF: Inter 4.1 (SIL Open Font License 1.1), incrustada en el ensamblado, para cualquier familia que
/// pida el documento (13/11/2026). La imagen de Docker no trae fuentes y PDFsharp no las busca en el sistema fuera de
/// Windows, así que sin esto no se podría pintar ningún texto.
/// </summary>
public sealed class InterFontResolver : IFontResolver
{
    public const string Family = "Inter";

    private static readonly object Gate = new();

    /// <summary>Lo instala como resolutor global de PDFsharp, una sola vez por proceso.</summary>
    public static void Install()
    {
        lock (Gate)
        {
            if (GlobalFontSettings.FontResolver is InterFontResolver) return;
            GlobalFontSettings.FontResolver = new InterFontResolver();
        }
    }

    public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic)
        => new((isBold, isItalic) switch
        {
            (true, true) => "Inter-BoldItalic",
            (true, false) => "Inter-Bold",
            (false, true) => "Inter-Italic",
            _ => "Inter-Regular",
        });

    public byte[]? GetFont(string faceName)
    {
        using var stream = typeof(InterFontResolver).Assembly.GetManifestResourceStream($"DotFoundry.Reporting.Fonts.{faceName}.ttf");
        if (stream is null) return null;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
