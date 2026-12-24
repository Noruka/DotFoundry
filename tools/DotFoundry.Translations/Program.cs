using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotFoundry.Extensions;
using DotFoundry.Metadata;

// dotfoundry-translations: collects an extension's English texts (captions of tables, fields, enums, pages, actions,
// widgets, Role Centers and jobs; layout captions, help texts and placeholders; and T("…") messages in code) and writes
// the missing ones, with empty values to translate, to Translations/{assembly}.{language}.json. Existing translations are
// kept. --check writes nothing and fails if any text is untranslated.
//
//   dotnet run --project tools/DotFoundry.Translations -- tests/Fixtures/Northwind.Crm --lang es
//   dotfoundry-translations . --lang es,fr --check
return Tool.Run(args);

internal static partial class Tool
{
    private static readonly JsonSerializerOptions FileFormat = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static int Run(string[] args)
    {
        string? path = null, assemblyPath = null;
        var languages = new List<string> { "es" };
        bool check = false, prune = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--lang": languages = [.. args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]; break;
                case "--assembly": assemblyPath = args[++i]; break;
                case "--check": check = true; break;
                case "--prune": prune = true; break;
                case "-h" or "--help": Usage(); return 0;
                default: path = args[i]; break;
            }
        }
        if (path is null) { Usage(); return 2; }

        var project = Directory.Exists(path) ? Directory.GetFiles(path, "*.csproj").SingleOrDefault() : path;
        if (project is null || !File.Exists(project))
        {
            Console.Error.WriteLine($"No project (.csproj) at {path}.");
            return 2;
        }
        var directory = Path.GetDirectoryName(Path.GetFullPath(project))!;
        var name = AssemblyNameOf(project);
        assemblyPath ??= FindAssembly(directory, name);

        var texts = new SortedSet<string>(StringComparer.Ordinal);
        if (assemblyPath is not null)
        {
            try
            {
                foreach (var text in FromMetadata(assemblyPath)) texts.Add(text);
            }
            catch (MetadataException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }
        else
            Console.Error.WriteLine($"warning: {name}.dll not found under {directory}/bin (build first); only the T(\"…\") messages of the sources are read.");
        foreach (var text in TranslatableTexts.FromSources(directory)) texts.Add(text);
        texts.RemoveWhere(string.IsNullOrWhiteSpace);

        var missing = 0;
        var folder = Path.Combine(directory, "Translations");
        foreach (var language in languages)
        {
            var known = Existing(folder, language);
            var file = Path.Combine(folder, $"{name}.{language}.json");
            var own = File.Exists(file) ? Read(file) : new Dictionary<string, string>(StringComparer.Ordinal);
            var untranslated = texts.Where(t => !known.TryGetValue(t, out var value) || value.Length == 0).ToList();
            missing += untranslated.Count;
            var stale = own.Keys.Where(k => !texts.Contains(k)).ToList();
            if (check)
            {
                foreach (var text in untranslated) Console.WriteLine($"{language}: missing \"{text}\"");
                Console.WriteLine($"{name} [{language}]: {texts.Count} texts, {untranslated.Count} without translation, {stale.Count} no longer used.");
                continue;
            }
            foreach (var text in untranslated.Where(t => !own.ContainsKey(t))) own[text] = "";
            if (prune) foreach (var key in stale) own.Remove(key);
            Directory.CreateDirectory(folder);
            Write(file, own);
            Console.WriteLine($"{file}: {texts.Count} texts, {untranslated.Count} to translate, {stale.Count} no longer used{(prune ? " (removed)" : "")}.");
        }
        return check && missing > 0 ? 1 : 0;
    }

    private static void Usage() => Console.WriteLine("""
        dotfoundry-translations <project folder or .csproj> [--lang es[,fr]] [--assembly path/to/Extension.dll] [--check] [--prune]
          Writes Translations/{Assembly}.{lang}.json with the texts still to translate (empty values) and keeps the ones translated.
          --check   writes nothing and fails if a text has no translation (for a build or a test).
          --prune   removes the texts the extension no longer uses.
        """);

    // ---- Metadata texts ----

    private static IEnumerable<string> FromMetadata(string assemblyPath)
    {
        var context = new ToolLoadContext(Path.GetDirectoryName(Path.GetFullPath(assemblyPath))!);
        var target = context.LoadFromAssemblyPath(Path.GetFullPath(assemblyPath));
        if (target.GetCustomAttribute<ExtensionAttribute>() is null) return TranslatableTexts.Enums(target);

        // Dependencies (in the same output folder): the model is compiled with them, and whatever this extension adds to
        // their page layouts (a page extension) belongs to this extension too.
        var others = Directory.GetFiles(Path.GetDirectoryName(Path.GetFullPath(assemblyPath))!, "*.dll")
            .Where(f => !string.Equals(Path.GetFullPath(f), Path.GetFullPath(assemblyPath), StringComparison.Ordinal))
            .Select(f => TryLoad(context, f))
            .Where(a => a is not null && a.GetCustomAttribute<ExtensionAttribute>() is not null)
            .Cast<Assembly>()
            .ToList();
        var with = MetadataCompiler.Compile([.. others, target]);
        // Without this extension the rest may not compile (runtime system tables that security relates to); in that case
        // additions to other extensions' pages are not counted.
        MetadataModel? without;
        try { without = MetadataCompiler.Compile(others); }
        catch (MetadataException) { without = null; }

        return TranslatableTexts.Of(with, target, without).Concat(TranslatableTexts.Enums(target));
    }

    private static Assembly? TryLoad(AssemblyLoadContext context, string file)
    {
        try { return context.LoadFromAssemblyName(AssemblyName.GetAssemblyName(file)); }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or FileNotFoundException) { return null; }
    }

    // ---- Files ----

    private static string AssemblyNameOf(string project)
    {
        var match = AssemblyNameElement().Match(File.ReadAllText(project));
        return match.Success ? match.Groups[1].Value.Trim() : Path.GetFileNameWithoutExtension(project);
    }

    private static string? FindAssembly(string directory, string name)
    {
        var bin = Path.Combine(directory, "bin");
        return Directory.Exists(bin)
            ? Directory.EnumerateFiles(bin, name + ".dll", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
            : null;
    }

    /// <summary>Everything already translated into a language in the folder's files (including files the tool did not generate).</summary>
    private static Dictionary<string, string> Existing(string folder, string language)
    {
        var known = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(folder)) return known;
        foreach (var file in Directory.GetFiles(folder, $"*.{language}.json"))
            foreach (var (key, value) in Read(file))
                if (value.Length > 0 || !known.ContainsKey(key)) known[key] = value;
        return known;
    }

    private static Dictionary<string, string> Read(string file)
        => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) ?? new(StringComparer.Ordinal);

    private static void Write(string file, Dictionary<string, string> texts)
    {
        var sorted = new SortedDictionary<string, string>(texts, StringComparer.Ordinal);
        var json = JsonSerializer.Serialize(sorted, FileFormat);
        File.WriteAllText(file, json + Environment.NewLine, new UTF8Encoding(false));
    }

    [GeneratedRegex("<AssemblyName>([^<]+)</AssemblyName>")]
    private static partial Regex AssemblyNameElement();

    /// <summary>Loads the extension and its dependencies from its output folder; DotFoundry.Sdk and the tool's assemblies come from the default context.</summary>
    private sealed class ToolLoadContext(string directory) : AssemblyLoadContext("dotfoundry-translations")
    {
        protected override Assembly? Load(AssemblyName name)
        {
            if (Default.Assemblies.Any(a => AssemblyName.ReferenceMatchesDefinition(a.GetName(), name))) return null;
            try { return Default.LoadFromAssemblyName(name); }
            catch (FileNotFoundException) { }
            var file = Path.Combine(directory, name.Name + ".dll");
            return File.Exists(file) ? LoadFromAssemblyPath(file) : null;
        }
    }
}
