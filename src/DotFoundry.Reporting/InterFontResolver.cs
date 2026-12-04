using PdfSharp.Fonts;

namespace DotFoundry.Reporting;

/// <summary>
/// PDF fonts: Inter 4.1 (SIL Open Font License 1.1), embedded in the assembly, for any family the document requests. The
/// Docker image has no fonts and PDFsharp does not look for system fonts outside Windows, so without this no text could
/// be rendered.
/// </summary>
public sealed class InterFontResolver : IFontResolver
{
    public const string Family = "Inter";

    private static readonly object Gate = new();

    /// <summary>Installs it as PDFsharp's global resolver, once per process.</summary>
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
