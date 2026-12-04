using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tables;

// dotfoundry-translations (punto 17 del plan SaaS, 15/10/2026): reúne los textos en inglés de una extensión (captions de
// tablas, campos, enumerados, páginas, acciones, widgets, Role Centers y jobs; captions, ayudas y marcadores de la
// disposición, y los mensajes T("…") del código) y deja Translations/{ensamblado}.{idioma}.json con los que falten, vacíos
// para traducir. Las traducciones que ya hay se conservan. --check no escribe: falla si queda algún texto sin traducir.
//
//   dotnet run --project tools/DotFoundry.Translations -- tests/Fixtures/Northwind.Crm --lang es
//   dotfoundry-translations . --lang es,fr --check
return Tool.Run(args);

internal static class Tool
{
    private static readonly HashSet<string> LayoutTexts = new(StringComparer.Ordinal)
    {
        "Caption", "CaptionKey", "Description", "Help", "HelpText", "Placeholder", "PlaceholderText", "Tooltip", "Confirm",
        "ReadOnlyMessage", "EmptyMessage", "Title", "Subtitle", "Label", "FinishCaption",
    };

    /// <summary>Listas de textos de la disposición: los párrafos de un paso de asistente (<c>Text(…)</c>).</summary>
    private static readonly HashSet<string> LayoutTextLists = new(StringComparer.Ordinal) { "Texts" };

    private static readonly Regex Call = new("""\bT\(\s*"((?:[^"\\]|\\.)*)"\s*[,)]""", RegexOptions.Compiled);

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
        foreach (var text in FromSources(directory)) texts.Add(text);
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

    // ---- Textos de los metadatos ----

    private static IEnumerable<string> FromMetadata(string assemblyPath)
    {
        var context = new ToolLoadContext(Path.GetDirectoryName(Path.GetFullPath(assemblyPath))!);
        var target = context.LoadFromAssemblyPath(Path.GetFullPath(assemblyPath));
        if (target.GetCustomAttribute<ExtensionAttribute>() is null) return EnumTexts(target);

        // Las extensiones de las que depende (en la misma carpeta de salida): el modelo se compila con ellas, y lo que la
        // disposición de sus páginas gana con esta extensión (una extensión de página) también es suyo.
        var others = Directory.GetFiles(Path.GetDirectoryName(Path.GetFullPath(assemblyPath))!, "*.dll")
            .Where(f => !string.Equals(Path.GetFullPath(f), Path.GetFullPath(assemblyPath), StringComparison.Ordinal))
            .Select(f => TryLoad(context, f))
            .Where(a => a is not null && a.GetCustomAttribute<ExtensionAttribute>() is not null)
            .Cast<Assembly>()
            .ToList();
        var with = MetadataCompiler.Compile([.. others, target]);
        // Sin esta extensión el resto puede no compilar (las tablas de sistema del runtime, que la seguridad relaciona):
        // entonces no se cuentan los añadidos a páginas ajenas.
        MetadataModel? without;
        try { without = MetadataCompiler.Compile(others); }
        catch (MetadataException) { without = null; }

        var texts = new List<string>();
        foreach (var table in with.Tables)
        {
            if (table.ClrType.Assembly == target && table.Extends is null) texts.Add(table.SourceCaption);
            texts.AddRange(table.Fields.Where(f => f.Property.DeclaringType?.Assembly == target).Select(f => f.SourceCaption));
        }
        texts.AddRange(EnumTexts(target));
        foreach (var page in with.Pages)
        {
            var own = page.ClrType.Assembly == target;
            if (own) texts.Add(page.SourceCaption);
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
        // Informes (13/11/2026): caption, niveles, columnas calculadas, textos fijos del PDF, hojas y columnas del Excel.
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

    /// <summary>Los textos fijos de un diseño PDF: los literales y los captions de las columnas, también dentro de las secciones.</summary>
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

    private static Assembly? TryLoad(AssemblyLoadContext context, string file)
    {
        try { return context.LoadFromAssemblyName(AssemblyName.GetAssemblyName(file)); }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or FileNotFoundException) { return null; }
    }

    private static IEnumerable<string> EnumTexts(Assembly assembly)
    {
        Type[] types;
        try { types = assembly.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { types = [.. ex.Types.OfType<Type>()]; }
        var closed = types.Where(t => t.IsEnum).SelectMany(t => Enum.GetNames(t).Select(n => FilterExpression.EnumCaption(t, n)));
        // Los valores de los enumerados extensibles que declara el ensamblado: los de su clase y los que añade a otros (20/11/2026).
        var extensible = types
            .Select(t => (Declarer: t, Enum: ExtensibleEnums.IsExtensible(t) ? t : t.GetCustomAttribute<ExtendsEnumAttribute>()?.EnumType))
            .Where(d => d.Enum is not null)
            .SelectMany(d => ExtensibleEnums.DeclaredFields(d.Declarer, d.Enum!))
            .Select(f => f.GetCustomAttribute<CaptionAttribute>()?.Key ?? ExtensibleEnums.Words(f.Name));
        return closed.Concat(extensible);
    }

    /// <summary>Las cadenas de texto visibles de una disposición (captions, ayudas, marcadores…), recorriendo sus registros.</summary>
    private static HashSet<string> LayoutStrings(object layout)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        Walk(layout, found, seen);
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
        // Solo los registros de la disposición: ni tipos, ni expresiones, ni los metadatos de tablas y campos (ya contados).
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

    // ---- Mensajes del código ----

    private static IEnumerable<string> FromSources(string directory)
    {
        var separator = Path.DirectorySeparatorChar;
        foreach (var file in Directory.EnumerateFiles(directory, "*.*", SearchOption.AllDirectories))
        {
            if (!file.EndsWith(".cs", StringComparison.Ordinal) && !file.EndsWith(".razor", StringComparison.Ordinal)) continue;
            if (file.Contains($"{separator}bin{separator}", StringComparison.Ordinal) || file.Contains($"{separator}obj{separator}", StringComparison.Ordinal)) continue;
            foreach (Match match in Call.Matches(File.ReadAllText(file)))
                yield return Unescape(match.Groups[1].Value);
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

    // ---- Ficheros ----

    private static string AssemblyNameOf(string project)
    {
        var match = Regex.Match(File.ReadAllText(project), "<AssemblyName>([^<]+)</AssemblyName>");
        return match.Success ? match.Groups[1].Value.Trim() : Path.GetFileNameWithoutExtension(project);
    }

    private static string? FindAssembly(string directory, string name)
    {
        var bin = Path.Combine(directory, "bin");
        return Directory.Exists(bin)
            ? Directory.EnumerateFiles(bin, name + ".dll", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
            : null;
    }

    /// <summary>Todo lo ya traducido a un idioma en los ficheros de la carpeta (también los que no genera la herramienta).</summary>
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
        var json = JsonSerializer.Serialize(sorted, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        File.WriteAllText(file, json + Environment.NewLine, new UTF8Encoding(false));
    }

    /// <summary>Carga la extensión y sus dependencias de su carpeta de salida; DotFoundry.Sdk y lo de la herramienta, del contexto por defecto.</summary>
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
