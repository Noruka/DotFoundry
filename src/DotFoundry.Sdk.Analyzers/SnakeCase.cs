using System.Text;

namespace DotFoundry.Sdk.Analyzers;

/// <summary>Copia de <c>DotFoundry.Metadata.Identifiers.ToSnakeCase</c>: el analizador no puede referenciar el framework.</summary>
public static class SnakeCase
{
    public static string From(string name)
    {
        var sb = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (c == '.' || c == '-' || c == ' ')
            {
                if (sb.Length > 0 && sb[sb.Length - 1] != '_') sb.Append('_');
                continue;
            }
            if (char.IsUpper(c))
            {
                var startsWord = i > 0 && sb.Length > 0 && sb[sb.Length - 1] != '_'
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

    public static bool IsValid(string name)
    {
        if (name.Length == 0 || name.Length > 63 || !(name[0] >= 'a' && name[0] <= 'z')) return false;
        foreach (var c in name)
        {
            if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_')) return false;
        }
        return true;
    }
}
