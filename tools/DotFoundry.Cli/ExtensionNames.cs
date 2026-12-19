using System.Text.RegularExpressions;

namespace DotFoundry.Cli;

/// <summary>
/// Rules and defaults for a new extension's details. They match the checks the platform runs when compiling the model
/// and validating the package, so errors surface on creation rather than on upload.
/// </summary>
public static partial class ExtensionNames
{
    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$")]
    private static partial Regex NamePattern();

    // Lowercase package id that yields a valid PostgreSQL schema (Identifiers.ToSnakeCase turns '.' and '-' into '_').
    [GeneratedRegex(@"^[a-z][a-z0-9]*([.\-_][a-z0-9]+)*$")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^\d+\.\d+\.\d+(\.\d+)?$")]
    private static partial Regex VersionPattern();

    /// <summary>PostgreSQL limit for the schema name, which is derived from the id.</summary>
    public const int MaxIdLength = 63;

    public const string DefaultVersion = "1.0.0";

    /// <summary>The development host's address (its launch settings): where <c>dotnet dotfoundry publish</c> installs by default.</summary>
    public const string DefaultDevUrl = "https://localhost:7501";

    /// <summary>The sandbox <c>dotnet dotfoundry publish</c> installs into by default: <c>sandbox</c> of the first organization.</summary>
    public const string DefaultDevEnvironment = "default/sandbox";

    public static string? DevUrlError(string url)
        => Uri.TryCreate(url.TrimEnd('/'), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? null
            : Texts.T("'{0}' is not an http(s) address.", url);

    public static string? DevEnvironmentError(string environment)
        => environment.Trim('/').Split('/') is [{ Length: > 0 }, { Length: > 0 }]
            ? null
            : Texts.T("'{0}' is not an environment: use organization/environment, like default/sandbox.", environment);

    /// <summary>A project and namespace name: <c>Contoso.Sales</c>.</summary>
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

    /// <summary>Default id: the name in lowercase (<c>Contoso.Sales</c> → <c>contoso.sales</c>), as in the template.</summary>
    public static string DefaultId(string name) => name.ToLowerInvariant();

    /// <summary>Default publisher: the first part of the name (<c>Contoso.Sales</c> → <c>Contoso</c>), as in the template.</summary>
    public static string DefaultPublisher(string name) => name.Split('.')[0];

    /// <summary>An http(s) URL or an existing folder; a folder is returned as its full path.</summary>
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
