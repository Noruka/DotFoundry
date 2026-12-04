using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace DotFoundry.Extensions;

/// <summary>
/// Una dependencia de <see cref="ExtensionAttribute.Dependencies"/>: el id de otra extensión y, si se escribe
/// <c>id&gt;=X.Y[.Z[.W]]</c>, la versión mínima que necesita. Sin versión vale cualquiera.
/// </summary>
public sealed record ExtensionDependency(string Id, Version? MinVersion)
{
    /// <summary>Lee <c>"acme.customers"</c> o <c>"acme.customers&gt;=1.2"</c>; con otra forma, <see cref="FormatException"/>.</summary>
    public static ExtensionDependency Parse(string text)
        => TryParse(text, out var dependency, out var error) ? dependency : throw new FormatException(error);

    public static bool TryParse(string? text, [NotNullWhen(true)] out ExtensionDependency? dependency, [NotNullWhen(false)] out string? error)
    {
        dependency = null;
        var value = text?.Trim() ?? string.Empty;
        var at = value.IndexOf(">=", StringComparison.Ordinal);
        var id = (at < 0 ? value : value[..at]).Trim();
        if (id.Length == 0 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
        {
            error = $"'{text}' is not a dependency: write the extension id, optionally followed by >= and its minimum version (\"acme.customers>=1.2\").";
            return false;
        }
        Version? min = null;
        if (at >= 0 && !ExtensionVersion.TryParse(value[(at + 2)..].Trim(), out min))
        {
            error = $"'{text}' has no valid minimum version after >=: write 2 to 4 numbers separated by dots (\"acme.customers>=1.2\").";
            return false;
        }
        dependency = new ExtensionDependency(id, min);
        error = null;
        return true;
    }

    /// <summary>¿La versión instalada cumple la mínima?</summary>
    public bool IsSatisfiedBy(Version installed) => MinVersion is null || ExtensionVersion.Compare(installed, MinVersion) >= 0;

    public override string ToString() => MinVersion is null ? Id : $"{Id}>={ExtensionVersion.Format(MinVersion)}";
}

/// <summary>
/// Versiones de extensión: de 2 a 4 números (<c>1.2</c>, <c>1.2.0</c>, <c>1.2.0.0</c> son la misma) y, en la de un paquete,
/// un sufijo preliminar opcional (<c>1.2.0-beta1</c>), que a igualdad de números es menor, como en NuGet.
/// </summary>
public static class ExtensionVersion
{
    /// <summary>Lee la parte numérica (sin sufijo) de una versión.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out Version? version)
    {
        version = null;
        var numbers = (text ?? string.Empty).Split('.');
        if (numbers.Length is < 2 or > 4)
            return false;
        var parts = new int[4];
        for (var i = 0; i < numbers.Length; i++)
        {
            if (numbers[i].Length == 0 || !numbers[i].All(char.IsAsciiDigit)
                || !int.TryParse(numbers[i], NumberStyles.None, CultureInfo.InvariantCulture, out parts[i]))
                return false;
        }
        version = new Version(parts[0], parts[1], parts[2], parts[3]);
        return true;
    }

    /// <summary>Lee una versión de paquete (<c>1.2.0</c> o <c>1.2.0-beta1+build</c>): sus números y su sufijo preliminar.</summary>
    public static bool TryParsePackage(string? text, [NotNullWhen(true)] out Version? version, out string? prerelease)
    {
        var value = text?.Trim() ?? string.Empty;
        var plus = value.IndexOf('+');
        if (plus >= 0) value = value[..plus];
        var dash = value.IndexOf('-');
        prerelease = dash >= 0 ? value[(dash + 1)..] : null;
        if (prerelease is { Length: 0 })
        {
            version = null;
            return false;
        }
        return TryParse(dash >= 0 ? value[..dash] : value, out version);
    }

    /// <summary>Compara dos versiones contando los números que faltan como 0 (<c>1.2</c> = <c>1.2.0.0</c>).</summary>
    public static int Compare(Version left, Version right)
    {
        static int Part(int value) => Math.Max(value, 0);
        var result = left.Major.CompareTo(right.Major);
        if (result == 0) result = left.Minor.CompareTo(right.Minor);
        if (result == 0) result = Part(left.Build).CompareTo(Part(right.Build));
        if (result == 0) result = Part(left.Revision).CompareTo(Part(right.Revision));
        return result;
    }

    /// <summary>Compara dos versiones de paquete: primero los números; a igualdad, la preliminar es menor (y entre dos, por orden de texto).</summary>
    public static int ComparePackage(string left, string right)
    {
        if (!TryParsePackage(left, out var l, out var lp) || !TryParsePackage(right, out var r, out var rp))
            return string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
        var result = Compare(l, r);
        if (result != 0) return result;
        if (lp is null) return rp is null ? 0 : 1;
        if (rp is null) return -1;
        return string.Compare(lp, rp, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Texto corto: <c>1.2.0</c> en lugar de <c>1.2.0.0</c>.</summary>
    public static string Format(Version version)
        => version.Revision > 0 ? version.ToString(4) : new Version(version.Major, version.Minor, Math.Max(version.Build, 0)).ToString(3);
}
