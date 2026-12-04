namespace DotFoundry.Cli;

/// <summary>
/// Lo que se sabe de la extensión que se va a crear: lo que vino por la línea de órdenes (null si no vino) y, después
/// del asistente, todo completo.
/// </summary>
public sealed class NewExtensionOptions
{
    public string? Name { get; set; }
    public string? DisplayName { get; set; }
    public string? Id { get; set; }
    public string? Publisher { get; set; }
    public string? Version { get; set; }
    public string? Description { get; set; }
    public string? Output { get; set; }
    public string? Source { get; set; }
    public string? DotFoundryVersion { get; set; }
    public bool? Sample { get; set; }
    public bool? Tests { get; set; }

    /// <summary>Sin preguntas: lo que falta toma su valor por defecto (el nombre es obligatorio).</summary>
    public bool Yes { get; set; }

    /// <summary>Carpeta de la plantilla; por defecto la que va con la herramienta.</summary>
    public string? Template { get; set; }

    /// <summary>
    /// Lee los argumentos de <c>new</c>: <c>[nombre] [-n|--name] [--id] [--display-name] [--publisher] [--version]
    /// [--description] [-o|--output] [--source] [--dotfoundry-version] [--sample [true|false]] [--no-sample]
    /// [--tests [true|false]] [--no-tests] [-y|--yes] [--template]</c>.
    /// </summary>
    public static NewExtensionOptions Parse(IReadOnlyList<string> args)
    {
        var options = new NewExtensionOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            string Value()
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    throw new CliException(CliErrors.InvalidArguments, Texts.T("The option {0} needs a value.", arg));
                return args[++i];
            }
            bool Flag()
            {
                if (i + 1 < args.Count && bool.TryParse(args[i + 1], out var value))
                {
                    i++;
                    return value;
                }
                if (i + 1 < args.Count && !args[i + 1].StartsWith('-'))
                    throw new CliException(CliErrors.InvalidArguments, Texts.T("The option {0} takes true or false, not '{1}'.", arg, args[i + 1]));
                return true;
            }

            switch (arg)
            {
                case "-n" or "--name": options.Name = Value(); break;
                case "--id": options.Id = Value(); break;
                case "--display-name": options.DisplayName = Value(); break;
                case "--publisher": options.Publisher = Value(); break;
                case "--version": options.Version = Value(); break;
                case "--description": options.Description = Value(); break;
                case "-o" or "--output": options.Output = Value(); break;
                case "--source": options.Source = Value(); break;
                case "--dotfoundry-version": options.DotFoundryVersion = Value(); break;
                case "--template": options.Template = Value(); break;
                case "--sample": options.Sample = Flag(); break;
                case "--no-sample": options.Sample = false; break;
                case "--tests": options.Tests = Flag(); break;
                case "--no-tests": options.Tests = false; break;
                case "-y" or "--yes": options.Yes = true; break;
                default:
                    if (arg.StartsWith('-') || options.Name is not null)
                        throw new CliException(CliErrors.InvalidArguments, Texts.T("Unknown option '{0}'.", arg));
                    options.Name = arg;
                    break;
            }
        }
        return options;
    }
}
