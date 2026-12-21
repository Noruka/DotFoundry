namespace DotFoundry.Metadata;

/// <summary>
/// The keyboard shortcuts of page actions (<see cref="Pages.PageActionAttribute.ShortcutKey"/>): parsing, the canonical
/// form (<c>Ctrl+Shift+Alt+Key</c>, the order the browser listener uses) and the shortcuts that are refused.
/// </summary>
public static class ShortcutKeys
{
    private static readonly string[] NamedKeys = ["Enter", "Delete", "Insert", "Home", "End", "PageUp", "PageDown"];

    /// <summary>
    /// Used by the browser (copy, paste, find, print, tabs, reload, developer tools) or by the platform (Ctrl+K search,
    /// Ctrl+Alt+F1 page inspection), in canonical form.
    /// </summary>
    public static IReadOnlySet<string> Reserved { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "Ctrl+A", "Ctrl+C", "Ctrl+V", "Ctrl+X", "Ctrl+Z", "Ctrl+Y", "Ctrl+F", "Ctrl+G", "Ctrl+H", "Ctrl+J", "Ctrl+P",
        "Ctrl+R", "Ctrl+S", "Ctrl+T", "Ctrl+W", "Ctrl+N", "Ctrl+L", "Ctrl+D", "Ctrl+O", "Ctrl+U", "Ctrl+Q",
        "Ctrl+Shift+T", "Ctrl+Shift+N", "Ctrl+Shift+W", "Ctrl+Shift+I", "Ctrl+Shift+J", "Ctrl+Shift+C", "Ctrl+Shift+R",
        "Ctrl+Shift+Delete", "Ctrl+Shift+Z",
        "Ctrl+0", "Ctrl+1", "Ctrl+2", "Ctrl+3", "Ctrl+4", "Ctrl+5", "Ctrl+6", "Ctrl+7", "Ctrl+8", "Ctrl+9",
        "Ctrl+Home", "Ctrl+End", "Ctrl+PageUp", "Ctrl+PageDown", "Ctrl+Delete", "Ctrl+Enter",
        "F1", "F3", "F5", "F6", "F7", "F11", "F12", "Ctrl+F5", "Shift+F5", "Alt+F4", "Ctrl+F4", "Alt+Home",
        "Ctrl+K", "Ctrl+Alt+F1",
    };

    /// <summary>
    /// Parses <paramref name="text"/> into its canonical form. False, with the reason in <paramref name="error"/>, if it is
    /// not a shortcut or it is refused.
    /// </summary>
    public static bool TryNormalize(string? text, out string canonical, out string? error)
    {
        canonical = string.Empty;
        error = null;
        var parts = (text ?? string.Empty).Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || parts.Any(p => p.Length == 0))
        {
            error = "it is empty or has an empty part";
            return false;
        }
        bool ctrl = false, shift = false, alt = false;
        foreach (var modifier in parts[..^1])
        {
            ref var flag = ref Modifier(modifier, ref ctrl, ref shift, ref alt, out var known);
            if (!known)
            {
                error = $"'{modifier}' is not a modifier (Ctrl, Shift or Alt) or it is not the last part";
                return false;
            }
            if (flag)
            {
                error = $"'{modifier}' is repeated";
                return false;
            }
            flag = true;
        }
        var key = Key(parts[^1]);
        if (key is null)
        {
            error = $"'{parts[^1]}' is not a supported key (a letter, a digit, F1–F12, Enter, Delete, Insert, Home, End, PageUp or PageDown)";
            return false;
        }
        var isFunction = key.Length > 1 && key[0] == 'F' && char.IsDigit(key[1]);
        if (shift && key.Length == 1 && char.IsAsciiDigit(key[0]))
        {
            error = $"Shift+{key} types a symbol on most keyboards, so the browser never reports '{key}'";
            return false;
        }
        if (!isFunction && !ctrl && !alt)
        {
            error = $"'{key}' needs Ctrl or Alt, so that typing in a field is not taken over";
            return false;
        }
        canonical = string.Join('+', new[] { ctrl ? "Ctrl" : null, shift ? "Shift" : null, alt ? "Alt" : null, key }.OfType<string>());
        if (Reserved.Contains(canonical))
        {
            error = $"{canonical} is already used by the browser or the platform";
            canonical = string.Empty;
            return false;
        }
        return true;
    }

    private static ref bool Modifier(string name, ref bool ctrl, ref bool shift, ref bool alt, out bool known)
    {
        known = true;
        if (name.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || name.Equals("Control", StringComparison.OrdinalIgnoreCase)) return ref ctrl;
        if (name.Equals("Shift", StringComparison.OrdinalIgnoreCase)) return ref shift;
        if (name.Equals("Alt", StringComparison.OrdinalIgnoreCase)) return ref alt;
        known = false;
        return ref ctrl;
    }

    private static string? Key(string key)
    {
        if (key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]))
            return key.ToUpperInvariant();
        if (key.Length is 2 or 3 && (key[0] is 'F' or 'f') && int.TryParse(key[1..], out var number) && number is >= 1 and <= 12)
            return $"F{number}";
        return NamedKeys.FirstOrDefault(named => named.Equals(key, StringComparison.OrdinalIgnoreCase));
    }
}
