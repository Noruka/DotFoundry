using System.Text.RegularExpressions;

namespace DotFoundry.Cli;

/// <summary>
/// Reglas y valores por defecto de los datos de una extensión nueva. Son las mismas que comprueba la plataforma al
/// compilar el modelo y al validar el paquete, para que el error salga al crearla y no al subirla.
/// </summary>
public static partial class ExtensionNames
{
    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$")]
    private static partial Regex NamePattern();

    // Id de paquete en minúsculas que da un esquema de PostgreSQL válido (Identifiers.ToSnakeCase: '.' y '-' pasan a '_').
    [GeneratedRegex(@"^[a-z][a-z0-9]*([.\-_][a-z0-9]+)*$")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^\d+\.\d+\.\d+(\.\d+)?$")]
    private static partial Regex VersionPattern();

    /// <summary>Límite de PostgreSQL para el nombre del esquema, que sale del id.</summary>
    public const int MaxIdLength = 63;

    public const string DefaultVersion = "1.0.0";

    /// <summary>Un nombre de proyecto y de espacio de nombres: <c>Contoso.Sales</c>.</summary>
    public static string? NameError(string name)
        => NamePattern().IsMatch(name) ? null : Texts.T("'{0}' is not a valid project name: use letters, digits and dots, like Contoso.Sales.", name);

    public static string? IdError(string id)
    {
        if (id.Length > MaxIdLength || !IdPattern().IsMatch(id))
            return Texts.T("'{0}' is not a valid extension id: lowercase letters and digits separated by '.', '-' or '_', at most {1} characters, like contoso.sales.", id, MaxIdLength);
        if (id == "dotfoundry" || id.StartsWith("dotfoundry.", StringComparison.Ordinal) || id.StartsWith("dotfoundry-", StringComparison.Ordinal))
            return Texts.T("The extension id '{0}' is reserved for the platform.", id);
        return null;
    }

    public static string? VersionError(string version)
        => VersionPattern().IsMatch(version) ? null : Texts.T("'{0}' is not a valid version: use major.minor.patch, like 1.0.0.", version);

    /// <summary>El id por defecto: el nombre en minúsculas (<c>Contoso.Sales</c> → <c>contoso.sales</c>), como la plantilla.</summary>
    public static string DefaultId(string name) => name.ToLowerInvariant();

    /// <summary>El editor por defecto: la primera parte del nombre (<c>Contoso.Sales</c> → <c>Contoso</c>), como la plantilla.</summary>
    public static string DefaultPublisher(string name) => name.Split('.')[0];

    /// <summary>Una dirección http(s) o una carpeta que existe; la carpeta se devuelve con su ruta completa.</summary>
    public static string? SourceError(string source, out string normalized)
    {
        normalized = source;
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            return null;
        var full = Path.GetFullPath(source);
        if (!Directory.Exists(full))
            return Texts.T("The package source '{0}' is not an http(s) address or an existing folder.", source);
        normalized = full;
        return null;
    }
}
