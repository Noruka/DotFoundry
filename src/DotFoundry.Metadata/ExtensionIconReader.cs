using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace DotFoundry.Metadata;

/// <summary>
/// An icon of an extension, sanitized: the root attributes that shape it (<c>viewBox</c>, fill, stroke…) and the inner
/// markup, made only of drawing elements and presentation attributes. Safe to write into the page as SVG.
/// </summary>
public sealed record ExtensionIcon(string Name, string ViewBox, IReadOnlyDictionary<string, string> Attributes, string Body);

/// <summary>
/// Reads the <c>Icons/*.svg</c> resources of an extension assembly and sanitizes them. An SVG can carry scripts, event
/// handlers, external references and styles; only an allow-list of drawing elements and presentation attributes is
/// kept, everything else is dropped. A file that cannot be read as SVG is <c>DF0482</c>.
/// </summary>
public static partial class ExtensionIconReader
{
    /// <summary>Largest icon file accepted.</summary>
    public const int MaxFileSize = 64 * 1024;

    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string Prefix = "Icons/";

    private static readonly HashSet<string> Elements = new(StringComparer.Ordinal)
    {
        "g", "path", "circle", "ellipse", "line", "polyline", "polygon", "rect",
    };

    private static readonly HashSet<string> RootAttributes = new(StringComparer.Ordinal)
    {
        "fill", "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin", "stroke-miterlimit", "fill-rule", "clip-rule",
    };

    private static readonly HashSet<string> DrawingAttributes = new(StringComparer.Ordinal)
    {
        "d", "cx", "cy", "r", "rx", "ry", "x", "y", "x1", "y1", "x2", "y2", "width", "height", "points", "transform",
        "fill", "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin", "stroke-miterlimit", "stroke-dasharray",
        "stroke-dashoffset", "fill-rule", "clip-rule", "opacity", "fill-opacity", "stroke-opacity",
    };

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex ValidName();

    /// <summary>A value can only be numbers, path data, a color or a keyword: nothing that loads or runs something.</summary>
    [GeneratedRegex(@"^[a-zA-Z0-9 .,#%()+\-]*$")]
    private static partial Regex SafeValue();

    [GeneratedRegex(@"^-?[0-9.]+([ ,]+-?[0-9.]+){3}$")]
    private static partial Regex ValidViewBox();

    /// <summary>The icons of an extension assembly, by file name; files that cannot be used go to <paramref name="errors"/>.</summary>
    public static IReadOnlyDictionary<string, ExtensionIcon> Read(Assembly assembly, string extensionId, List<MetadataError> errors)
    {
        var icons = new Dictionary<string, ExtensionIcon>(StringComparer.Ordinal);
        foreach (var resource in assembly.GetManifestResourceNames().Where(r => r.StartsWith(Prefix, StringComparison.Ordinal)
                     && r.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            var name = resource[Prefix.Length..^4];
            if (!ValidName().IsMatch(name))
            {
                errors.Add(new(MetadataErrorCodes.InvalidIconFile, $"Icon file '{name}.svg' must be named in lowercase words joined by hyphens, like 'truck-trailer.svg'.", extensionId));
                continue;
            }
            using var stream = assembly.GetManifestResourceStream(resource);
            if (stream is null) continue;
            if (stream.Length > MaxFileSize)
            {
                errors.Add(new(MetadataErrorCodes.InvalidIconFile, $"Icon '{name}.svg' is larger than {MaxFileSize / 1024} KB.", extensionId));
                continue;
            }
            var icon = Sanitize(name, stream, out var error);
            if (icon is null)
                errors.Add(new(MetadataErrorCodes.InvalidIconFile, $"Icon '{name}.svg' {error}", extensionId));
            else
                icons[name] = icon;
        }
        return icons;
    }

    /// <summary>Reads an SVG and keeps only what draws it; null with the reason when it cannot be used.</summary>
    public static ExtensionIcon? Sanitize(string name, Stream svg, out string? error)
    {
        XDocument document;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxFileSize * 2 };
            using var reader = XmlReader.Create(svg, settings);
            document = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            error = $"is not valid XML: {ex.Message}";
            return null;
        }
        var root = document.Root;
        if (root is null || root.Name.LocalName != "svg" || (root.Name.NamespaceName != SvgNamespace && root.Name.NamespaceName != ""))
        {
            error = "is not an SVG: its root element must be <svg>.";
            return null;
        }

        var viewBox = (string?)root.Attribute("viewBox") ?? "0 0 24 24";
        if (!ValidViewBox().IsMatch(viewBox.Trim()))
        {
            error = $"has an invalid viewBox '{viewBox}'.";
            return null;
        }
        var attributes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var attribute in root.Attributes())
        {
            if (attribute.Name.NamespaceName == "" && RootAttributes.Contains(attribute.Name.LocalName) && SafeValue().IsMatch(attribute.Value))
                attributes[attribute.Name.LocalName] = attribute.Value;
        }
        // An icon exported without colors is drawn in the text color, so it follows the theme like the built-in ones.
        if (!attributes.ContainsKey("fill") && !attributes.ContainsKey("stroke")) attributes["fill"] = "currentColor";

        var body = new StringBuilder();
        foreach (var child in root.Elements()) Write(child, body);
        if (body.Length == 0)
        {
            error = "has nothing to draw: only g, path, circle, ellipse, line, polyline, polygon and rect are kept.";
            return null;
        }
        error = null;
        return new ExtensionIcon(name, viewBox.Trim(), attributes, body.ToString());
    }

    private static void Write(XElement element, StringBuilder body)
    {
        if (element.Name.NamespaceName is not (SvgNamespace or "") || !Elements.Contains(element.Name.LocalName)) return;
        var tag = element.Name.LocalName;
        body.Append('<').Append(tag);
        foreach (var attribute in element.Attributes())
        {
            if (attribute.Name.NamespaceName != "" || !DrawingAttributes.Contains(attribute.Name.LocalName) || !SafeValue().IsMatch(attribute.Value)) continue;
            body.Append(' ').Append(attribute.Name.LocalName).Append("=\"").Append(attribute.Value).Append('"');
        }
        var children = new StringBuilder();
        if (tag == "g")
            foreach (var child in element.Elements()) Write(child, children);
        if (children.Length == 0) body.Append("/>");
        else body.Append('>').Append(children).Append("</").Append(tag).Append('>');
    }

    /// <summary>The full markup of the icon, as the UI writes it.</summary>
    public static string ToSvg(ExtensionIcon icon, int size, string? cssClass = null)
    {
        var svg = new StringBuilder();
        svg.Append("<svg xmlns=\"").Append(SvgNamespace).Append("\" width=\"").Append(size.ToString(CultureInfo.InvariantCulture))
            .Append("\" height=\"").Append(size.ToString(CultureInfo.InvariantCulture)).Append("\" viewBox=\"").Append(icon.ViewBox).Append('"');
        foreach (var (key, value) in icon.Attributes) svg.Append(' ').Append(key).Append("=\"").Append(value).Append('"');
        svg.Append(" aria-hidden=\"true\" class=\"lucide-icon");
        if (!string.IsNullOrWhiteSpace(cssClass)) svg.Append(' ').Append(System.Net.WebUtility.HtmlEncode(cssClass));
        svg.Append("\">").Append(icon.Body).Append("</svg>");
        return svg.ToString();
    }
}
