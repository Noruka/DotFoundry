using System.Globalization;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.NumberSeries;

/// <summary>
/// Aritmética de los números de una serie: el número es el último tramo de dígitos del texto
/// («INV-2026-0009» → 0009), que se incrementa conservando el prefijo, el sufijo y el ancho («INV-2026-0010»; «A99» → «A100»).
/// </summary>
public static class NumberText
{
    public static bool HasNumber(string text) => text.Any(char.IsAsciiDigit);

    /// <summary>El texto con su último tramo de dígitos aumentado en <paramref name="by"/>.</summary>
    public static string Increment(string text, int by)
    {
        var (start, length) = LastNumber(text) ?? throw new PlatformException(T("{0} does not contain a number to increment.", text));
        var number = decimal.Parse(text.AsSpan(start, length), CultureInfo.InvariantCulture) + by;
        var digits = number.ToString(CultureInfo.InvariantCulture).PadLeft(length, '0');
        return string.Concat(text.AsSpan(0, start), digits, text.AsSpan(start + length));
    }

    /// <summary>Compara dos números de la misma serie por su valor (con el mismo prefijo, «A9» &lt; «A10»); si no, como texto.</summary>
    public static int Compare(string a, string b)
    {
        if (LastNumber(a) is { } x && LastNumber(b) is { } y && a[..x.Start] == b[..y.Start])
            return decimal.Parse(a.AsSpan(x.Start, x.Length), CultureInfo.InvariantCulture).CompareTo(decimal.Parse(b.AsSpan(y.Start, y.Length), CultureInfo.InvariantCulture));
        return string.CompareOrdinal(a, b);
    }

    private static (int Start, int Length)? LastNumber(string text)
    {
        var end = text.Length - 1;
        while (end >= 0 && !char.IsAsciiDigit(text[end])) end--;
        if (end < 0) return null;
        var start = end;
        while (start > 0 && char.IsAsciiDigit(text[start - 1])) start--;
        return (start, end - start + 1);
    }
}
