using System.Text;
using System.Text.RegularExpressions;

namespace DotFoundry.Metadata;

/// <summary>Reglas de los nombres físicos de tablas, campos y esquemas: snake_case en minúsculas, como los nombres de PostgreSQL.</summary>
public static partial class Identifiers
{
    /// <summary>Límite de PostgreSQL para un identificador.</summary>
    public const int MaxLength = 63;

    [GeneratedRegex("^[a-z][a-z0-9_]*$")]
    private static partial Regex ValidId();

    public static bool IsValid(string id) => id.Length is > 0 and <= MaxLength && ValidId().IsMatch(id);

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex ValidIcon();

    /// <summary>Un nombre de icono de Lucide: palabras en minúsculas unidas por guiones (<c>trending-up</c>, <c>rows-3</c>).</summary>
    public static bool IsValidIcon(string icon) => ValidIcon().IsMatch(icon);

    /// <summary>Convierte un nombre de C# en snake_case: <c>CreditLimit</c> → <c>credit_limit</c>, <c>VATNo</c> → <c>vat_no</c>, <c>Acme.Sales</c> → <c>acme_sales</c>.</summary>
    public static string ToSnakeCase(string name)
    {
        var sb = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (c is '.' or '-' or ' ')
            {
                if (sb.Length > 0 && sb[^1] != '_') sb.Append('_');
                continue;
            }
            if (char.IsUpper(c))
            {
                var startsWord = i > 0 && sb.Length > 0 && sb[^1] != '_'
                    && (char.IsLower(name[i - 1]) || char.IsDigit(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1])));
                if (startsWord) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
