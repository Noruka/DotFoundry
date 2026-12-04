namespace DotFoundry.Cli;

/// <summary>
/// Completa los datos de la extensión: lo que vino por la línea de órdenes se comprueba y lo que falta se pregunta (con su
/// valor por defecto entre corchetes; Enter lo acepta) o, sin preguntas, toma el valor por defecto. Un valor no válido
/// se vuelve a preguntar; por la línea de órdenes es un error <c>DF</c>.
/// </summary>
public sealed class NewExtensionWizard(TextReader input, TextWriter output, bool interactive)
{
    public NewExtensionOptions Complete(NewExtensionOptions options, string dotfoundryVersion)
    {
        if (interactive)
        {
            output.WriteLine(Texts.T("New DotFoundry extension. Press Enter to accept the value in brackets."));
            output.WriteLine();
        }

        options.Name = Field(options.Name, Texts.T("Project name (namespace)"), null, ExtensionNames.NameError, CliErrors.InvalidName)
            ?? throw new CliException(CliErrors.MissingName, Texts.T("The extension needs a name: dotnet dotfoundry new Contoso.Sales."));
        var name = options.Name;
        options.DisplayName = Field(options.DisplayName, Texts.T("Display name"), name, Required, CliErrors.InvalidName)!;
        options.Id = Field(options.Id, Texts.T("Extension id (package id)"), ExtensionNames.DefaultId(name), ExtensionNames.IdError, CliErrors.InvalidId)!;
        options.Publisher = Field(options.Publisher, Texts.T("Publisher"), ExtensionNames.DefaultPublisher(name), Required, CliErrors.InvalidName)!;
        options.Version = Field(options.Version, Texts.T("Version"), ExtensionNames.DefaultVersion, ExtensionNames.VersionError, CliErrors.InvalidVersion)!;
        options.Description = Field(options.Description, Texts.T("Description"), Texts.T("A DotFoundry extension."), Required, CliErrors.InvalidName)!;
        options.Sample = YesNo(options.Sample, Texts.T("Add the sample tables and pages (items and categories)?"), true);
        options.Tests = YesNo(options.Tests, Texts.T("Add the test project (DotFoundry.Testing)?"), true);
        options.Output = Field(options.Output, Texts.T("Folder"), Path.Combine(".", name), OutputError, CliErrors.OutputNotEmpty)!;
        options.Source = Field(options.Source ?? (interactive ? null : ""), Texts.T("DotFoundry package source (folder or URL, empty for nuget.org)"), "", SourceError, CliErrors.InvalidSource);
        if (options.Source is { Length: > 0 } source)
        {
            ExtensionNames.SourceError(source, out var normalized);
            options.Source = normalized;
        }
        options.DotFoundryVersion ??= dotfoundryVersion;
        if (ExtensionNames.VersionError(options.DotFoundryVersion) is { } versionError)
            throw new CliException(CliErrors.InvalidVersion, versionError);
        return options;
    }

    /// <summary>En modo con preguntas, enseña el resumen y pide confirmación.</summary>
    public bool Confirm(NewExtensionOptions options)
    {
        if (!interactive) return true;
        output.WriteLine();
        output.WriteLine(Texts.T("Summary"));
        Line(Texts.T("Project"), options.Name!);
        Line(Texts.T("Display name"), options.DisplayName!);
        Line(Texts.T("Extension id"), options.Id!);
        Line(Texts.T("Publisher"), options.Publisher!);
        Line(Texts.T("Version"), options.Version!);
        Line(Texts.T("Description"), options.Description!);
        Line(Texts.T("Sample content"), options.Sample!.Value ? Texts.T("yes") : Texts.T("no"));
        Line(Texts.T("Test project"), options.Tests!.Value ? Texts.T("yes") : Texts.T("no"));
        Line(Texts.T("Folder"), Path.GetFullPath(options.Output!));
        Line(Texts.T("Package source"), options.Source is { Length: > 0 } s ? s : "nuget.org");
        Line("DotFoundry.Sdk", options.DotFoundryVersion!);
        output.WriteLine();
        return YesNo(null, Texts.T("Create the extension?"), true);
    }

    private void Line(string label, string value) => output.WriteLine($"  {label,-16} {value}");

    private static string? Required(string value) => string.IsNullOrWhiteSpace(value) ? Texts.T("A value is required.") : null;

    private static string? OutputError(string folder)
    {
        var full = Path.GetFullPath(folder);
        return Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any()
            ? Texts.T("The folder '{0}' already exists and is not empty.", full)
            : null;
    }

    private static string? SourceError(string source) => source.Length == 0 ? null : ExtensionNames.SourceError(source, out _);

    private string? Field(string? given, string question, string? defaultValue, Func<string, string?> validate, string code)
    {
        if (given is not null)
        {
            if (validate(given) is { } error) throw new CliException(code, error);
            return given;
        }
        if (!interactive)
        {
            if (defaultValue is null) return null;
            if (validate(defaultValue) is { } error) throw new CliException(code, error);
            return defaultValue;
        }
        while (true)
        {
            output.Write(defaultValue is { Length: > 0 } ? $"{question} [{defaultValue}]: " : $"{question}: ");
            var answer = input.ReadLine();
            if (answer is null)
            {
                // Fin de la entrada: vale el valor por defecto, si lo hay y es válido.
                output.WriteLine();
                if (defaultValue is null) return null;
                if (validate(defaultValue) is { } error) throw new CliException(code, error);
                return defaultValue;
            }
            answer = answer.Trim();
            var value = answer.Length == 0 ? defaultValue : answer;
            if (value is null)
            {
                output.WriteLine("  " + Texts.T("A value is required."));
                continue;
            }
            if (validate(value) is { } invalid)
            {
                output.WriteLine("  " + invalid);
                continue;
            }
            return value;
        }
    }

    private bool YesNo(bool? given, string question, bool defaultValue)
    {
        if (given is { } value) return value;
        if (!interactive) return defaultValue;
        var yes = Texts.T("y");
        var no = Texts.T("n");
        var hint = defaultValue ? $"{yes.ToUpperInvariant()}/{no}" : $"{yes}/{no.ToUpperInvariant()}";
        while (true)
        {
            output.Write($"{question} [{hint}]: ");
            var answer = input.ReadLine()?.Trim().ToLowerInvariant();
            if (answer is null) { output.WriteLine(); return defaultValue; }
            if (answer.Length == 0) return defaultValue;
            if (answer == yes || answer == "y" || answer == "yes" || answer == Texts.T("yes")) return true;
            if (answer == no || answer == "n" || answer == "no") return false;
            output.WriteLine("  " + Texts.T("Answer {0} or {1}.", yes, no));
        }
    }
}
