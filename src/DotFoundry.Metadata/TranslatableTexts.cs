using System.Collections;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using DotFoundry.Extensions;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>
/// The English texts of an assembly that the UI shows and therefore need a translation: captions of tables, fields, enum
/// values, pages, actions, widgets, Role Centers, jobs, reports and usage categories; field tooltips and page about texts; layout
/// captions, help texts, tooltips and placeholders; and the
/// literal messages passed to <c>T</c> in its sources. Used by <c>dotfoundry-translations</c> and by the platform's own translation test.
/// </summary>
public static partial class TranslatableTexts
{
    private static readonly HashSet<string> LayoutTexts = new(StringComparer.Ordinal)
    {
        "Caption", "CaptionKey", "Description", "Help", "HelpText", "Placeholder", "PlaceholderText", "Tooltip", "ToolTip", "ToolTipText", "Confirm",
        "ReadOnlyMessage", "EmptyMessage", "Title", "Subtitle", "Label", "FinishCaption",
    };

    /// <summary>Layout text lists: the paragraphs of a wizard step (<c>Text(…)</c>).</summary>
    private static readonly HashSet<string> LayoutTextLists = new(StringComparer.Ordinal) { "Texts" };

    [GeneratedRegex("""\bT\(\s*"((?:[^"\\]|\\.)*)"\s*[,)]""")]
    private static partial Regex Call();

    /// <summary>
    /// The texts <paramref name="target"/> declares in a model compiled with it (<paramref name="with"/>). Given the model
    /// compiled without it (<paramref name="without"/>), what it adds to other extensions' page layouts counts too.
    /// Enum values are not included: see <see cref="Enums(Assembly)"/> and <see cref="Enums(MetadataModel, Assembly)"/>.
    /// </summary>
    public static IEnumerable<string> Of(MetadataModel with, Assembly target, MetadataModel? without = null)
    {
        var texts = new List<string>();
        foreach (var table in with.Tables)
        {
            if (table.ClrType.Assembly == target && table.Extends is null) texts.Add(table.SourceCaption);
            texts.AddRange(table.Fields.Where(f => f.Property.DeclaringType?.Assembly == target).Select(f => f.SourceCaption));
            texts.AddRange(table.Fields.Where(f => f.Property.DeclaringType?.Assembly == target).Select(f => f.SourceToolTip).OfType<string>());
        }
        foreach (var page in with.Pages)
        {
            var own = page.ClrType.Assembly == target;
            if (own) texts.Add(page.SourceCaption);
            if (own && page.SourceAboutText is { } about) texts.Add(about);
            foreach (var action in page.Actions.Where(a => a.Method.DeclaringType?.Assembly == target))
                texts.AddRange(new[] { action.SourceCaption, action.Confirm, action.Tooltip, action.Group }.OfType<string>());
            if (!own && without is null) continue;
            var layout = LayoutStrings(page.Layout);
            if (!own && without!.FindPage(page.Name) is { } before)
                layout.ExceptWith(LayoutStrings(before.Layout));
            texts.AddRange(layout);
        }
        foreach (var widget in with.Widgets.Where(w => w.ClrType.Assembly == target))
        {
            texts.Add(widget.SourceCaption);
            texts.AddRange(LayoutStrings(widget.Layout));
        }
        foreach (var roleCenter in with.RoleCenters.Where(r => r.ClrType.Assembly == target))
        {
            texts.Add(roleCenter.SourceCaption);
            if (roleCenter.Profile?.Caption is { } profile) texts.Add(profile);
        }
        texts.AddRange(with.Jobs.Where(j => j.ClrType.Assembly == target).Select(j => j.SourceCaption));
        texts.AddRange(with.UsageCategories.Where(c => c.ClrType.Assembly == target).Select(c => c.SourceCaption));
        // Reports: caption, data items, computed columns, fixed PDF texts, Excel sheets and columns.
        foreach (var report in with.Reports.Where(r => r.ClrType.Assembly == target))
        {
            texts.Add(report.SourceCaption);
            foreach (var item in report.AllItems)
            {
                if (item.CaptionKey is { } caption) texts.Add(caption);
                texts.AddRange(item.Computed.Select(c => c.Name));
            }
            texts.AddRange(PdfTexts(report.Pdf.Header).Concat(PdfTexts(report.Pdf.Footer)).Concat(PdfTexts(report.Pdf.Body)));
            foreach (var sheet in report.Excel.Sheets)
            {
                texts.Add(sheet.Name);
                texts.AddRange(sheet.Columns.Select(c => c.CaptionKey).OfType<string>());
            }
        }
        foreach (var page in with.Pages.Where(p => p.ClrType.Assembly == target))
            texts.AddRange(page.Reports.Select(r => r.CaptionKey).OfType<string>());
        return texts;
    }

    /// <summary>
    /// Captions of every enum value the assembly declares: its C# enums and its extensible enum values, including those it
    /// adds to other enums.
    /// </summary>
    public static IEnumerable<string> Enums(Assembly assembly)
    {
        Type[] types;
        try { types = assembly.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { types = [.. ex.Types.OfType<Type>()]; }
        var closed = types.Where(t => t.IsEnum).SelectMany(t => Enum.GetNames(t).Select(n => FilterExpression.EnumCaption(t, n)));
        var extensible = types
            .Select(t => (Declarer: t, Enum: ExtensibleEnums.IsExtensible(t) ? t : t.GetCustomAttribute<ExtendsEnumAttribute>()?.EnumType))
            .Where(d => d.Enum is not null)
            .SelectMany(d => ExtensibleEnums.DeclaredFields(d.Declarer, d.Enum!))
            .Select(f => f.GetCustomAttribute<CaptionAttribute>()?.Key ?? ExtensibleEnums.Words(f.Name));
        return closed.Concat(extensible);
    }

    /// <summary>Captions of the enum values the UI can show for the fields and page variables of the model that the assembly declares.</summary>
    public static IEnumerable<string> Enums(MetadataModel model, Assembly assembly)
        => model.Enums.SelectMany(e => e.Values).Where(v => v.Assembly == assembly).Select(v => v.SourceCaption);

    /// <summary>The literal messages passed to <c>T</c> in the <c>.cs</c> and <c>.razor</c> files under a folder (without <c>bin</c> and <c>obj</c>).</summary>
    public static IEnumerable<string> FromSources(string directory)
    {
        var separator = Path.DirectorySeparatorChar;
        foreach (var file in Directory.EnumerateFiles(directory, "*.*", SearchOption.AllDirectories))
        {
            if (!file.EndsWith(".cs", StringComparison.Ordinal) && !file.EndsWith(".razor", StringComparison.Ordinal)) continue;
            if (file.Contains($"{separator}bin{separator}", StringComparison.Ordinal) || file.Contains($"{separator}obj{separator}", StringComparison.Ordinal)) continue;
            foreach (Match match in Call().Matches(File.ReadAllText(file)))
                yield return Unescape(match.Groups[1].Value);
        }
    }

    /// <summary>Fixed texts of a PDF layout: literals and column captions, including those inside sections.</summary>
    private static IEnumerable<string> PdfTexts(IEnumerable<DotFoundry.Reports.PdfElement> elements)
    {
        foreach (var element in elements)
        {
            switch (element)
            {
                case DotFoundry.Reports.PdfTextElement { Literal: { } literal }:
                    yield return literal;
                    break;
                case DotFoundry.Reports.PdfTableElement table:
                    foreach (var caption in table.Columns.Select(c => c.CaptionKey).OfType<string>()) yield return caption;
                    break;
                case DotFoundry.Reports.PdfForEachElement each:
                    foreach (var text in PdfTexts(each.Body)) yield return text;
                    break;
            }
        }
    }

    /// <summary>Visible strings of a layout (captions, help texts, placeholders...), found by walking its records.</summary>
    private static HashSet<string> LayoutStrings(object layout)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        Walk(layout, found, new HashSet<object>(ReferenceEqualityComparer.Instance));
        return found;
    }

    private static void Walk(object? value, HashSet<string> found, HashSet<object> seen)
    {
        if (value is null or string || value.GetType().IsPrimitive || value.GetType().IsEnum || !seen.Add(value)) return;
        if (value is IEnumerable items)
        {
            foreach (var item in items) Walk(item, found, seen);
            return;
        }
        var type = value.GetType();
        // Only layout records: no types, no expressions, and no table or field metadata (already counted).
        if (type.Namespace?.StartsWith("DotFoundry", StringComparison.Ordinal) != true || value is MemberInfo or Delegate
            || type.Namespace == "DotFoundry.Metadata" && type.Name.EndsWith("Metadata", StringComparison.Ordinal)) return;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.Name == "EqualityContract") continue;
            object? member;
            try { member = property.GetValue(value); }
            catch (TargetInvocationException) { continue; }
            if (member is string text)
            {
                if (LayoutTexts.Contains(property.Name)) found.Add(text);
            }
            else if (member is IEnumerable<string> texts && LayoutTextLists.Contains(property.Name))
                found.UnionWith(texts);
            else Walk(member, found, seen);
        }
    }

    private static string Unescape(string literal)
    {
        if (!literal.Contains('\\')) return literal;
        var builder = new StringBuilder(literal.Length);
        for (var i = 0; i < literal.Length; i++)
        {
            if (literal[i] != '\\' || i == literal.Length - 1) { builder.Append(literal[i]); continue; }
            builder.Append(literal[++i] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', '0' => '\0', var other => other });
        }
        return builder.ToString();
    }
}
