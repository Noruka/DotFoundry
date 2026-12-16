using DotFoundry.Pages;

namespace DotFoundry.Metadata;

public static partial class MetadataCompiler
{
    /// <summary>
    /// Every icon a page, a widget or a report button names is a built-in icon (<see cref="Icon"/>) or an icon of an
    /// installed extension (<c>DF0480</c>). The analyzer catches constants at build time; this also covers names computed
    /// at run time and packages built without the analyzer.
    /// </summary>
    private static void ValidateIcons(List<ExtensionMetadata> extensions, List<PageMetadata> pages, List<WidgetMetadata> widgets, List<MetadataError> errors)
    {
        var byId = extensions.GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        void Check(string? icon, string what, string? where)
        {
            if (string.IsNullOrEmpty(icon) || Icon.IsBuiltIn(icon)) return;
            var colon = icon.IndexOf(':');
            if (colon > 0 && byId.TryGetValue(icon[..colon], out var extension) && extension.Icons.ContainsKey(icon[(colon + 1)..])) return;
            errors.Add(new(MetadataErrorCodes.UnknownIcon, colon > 0
                ? $"{what} uses icon '{icon}', which no installed extension has (an extension icon is an SVG file in its Icons/ folder)."
                : $"{what} uses icon '{icon}', which is not a built-in icon; use a constant of Icon (Icon.ShoppingCart).", where));
        }

        foreach (var page in pages)
        {
            var where = page.ClrType.FullName;
            foreach (var action in page.Actions) Check(action.Icon, $"Action '{action.Name}'", where);
            foreach (var report in page.Reports) Check(report.Icon, $"The report button '{report.Report.Name}'", where);
            if (page.Layout.Diagram is { } diagram) Check(diagram.Icon, "The diagram", where);
            foreach (var step in page.Layout.Wizard?.Steps ?? [])
            {
                // The step indicator draws built-in icons only.
                if (Icon.IsExtensionIcon(step.Icon))
                    errors.Add(new(MetadataErrorCodes.UnknownIcon, $"Wizard step '{step.Caption}' uses the extension icon '{step.Icon}'; a wizard step shows built-in icons only (Icon).", where));
                else
                    Check(step.Icon, $"Wizard step '{step.Caption}'", where);
            }
        }
        foreach (var widget in widgets)
        {
            var where = widget.ClrType.FullName;
            Check(widget.Layout.Icon, $"Widget '{widget.Name}'", where);
            foreach (var link in widget.Layout.Links) Check(link.Icon, $"A link of widget '{widget.Name}'", where);
        }
    }
}
