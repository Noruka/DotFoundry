using System.Text.Json;
using DotFoundry.ControlPlane;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Security.Platform;

namespace DotFoundry.Tests;

/// <summary>
/// What <c>dotfoundry-translations --check</c> does, on the platform itself: every text of the system extensions
/// (captions, enum values, layout texts, actions) and every message passed to <c>T</c> under <c>src/</c> has a Spanish translation.
/// </summary>
public class PlatformTranslationsTests
{
    private static string Root
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "DotFoundry.slnx")))
                directory = directory.Parent;
            return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
        }
    }

    /// <summary>Every Spanish text of the platform: a text is looked up in every loaded catalog, so one of them is enough.</summary>
    private static Dictionary<string, string> Spanish()
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.es.json", SearchOption.AllDirectories)
                     .Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == "Translations"))
            foreach (var (key, value) in JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))!)
                if (value.Length > 0) texts[key] = value;
        return texts;
    }

    [Fact]
    public void Every_platform_text_has_a_Spanish_translation()
    {
        System.Reflection.Assembly[] system = [typeof(SystemExtension).Assembly, typeof(ControlPlaneExtension).Assembly, typeof(SecurityExtension).Assembly];
        var model = MetadataCompiler.Compile(system);
        var texts = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var assembly in system)
        {
            texts.UnionWith(TranslatableTexts.Of(model, assembly));
            texts.UnionWith(TranslatableTexts.Enums(model, assembly));
        }
        // The metadata tables are declared in the SDK and compiled into the system extension.
        foreach (var table in model.Tables.Where(t => t.ClrType.Namespace == "DotFoundry.Metadata"))
        {
            texts.Add(table.SourceCaption);
            texts.UnionWith(table.Fields.Where(f => f.Property.DeclaringType == table.ClrType).Select(f => f.SourceCaption));
            texts.UnionWith(table.Fields.Select(f => Nullable.GetUnderlyingType(f.ClrType) ?? f.ClrType).Where(t => t.IsEnum && t.Namespace == "DotFoundry.Metadata")
                .SelectMany(t => Enum.GetNames(t).Select(n => FilterExpression.EnumCaption(t, n))));
        }
        foreach (var project in Directory.GetDirectories(Path.Combine(Root, "src")))
            texts.UnionWith(TranslatableTexts.FromSources(project));
        texts.RemoveWhere(string.IsNullOrWhiteSpace);

        var spanish = Spanish();
        var missing = texts.Where(t => !spanish.ContainsKey(t)).ToList();
        Assert.True(missing.Count == 0, $"{missing.Count} texts without a Spanish translation:\n" + string.Join("\n", missing));
    }

    /// <summary>
    /// A translated text keeps the placeholders of its English key: a translated <c>{{Name}}</c> would be left unfilled in
    /// the email, and a missing <c>{0}</c> drops a value.
    /// </summary>
    [Fact]
    public void Translations_keep_the_placeholders_of_the_English_text()
    {
        var placeholder = new System.Text.RegularExpressions.Regex(@"\{\{\s*(\w+)\s*\}\}|\{(\d+)(?:[:,][^}]*)?\}");
        static SortedSet<string> Names(System.Text.RegularExpressions.Regex regex, string text)
            => new(regex.Matches(text).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value), StringComparer.Ordinal);
        // Keys without spaces are component resource ids (Blueprint's), not English texts.
        var wrong = Spanish().Where(t => t.Key.Contains(' ') && !Names(placeholder, t.Key).SetEquals(Names(placeholder, t.Value))).Select(t => t.Key).ToList();
        Assert.True(wrong.Count == 0, $"{wrong.Count} translations with other placeholders:\n" + string.Join("\n", wrong));
    }
}
