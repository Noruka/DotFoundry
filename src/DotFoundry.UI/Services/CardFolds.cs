namespace DotFoundry.UI.Services;

/// <summary>
/// Whether each card group and each collapsible subpage is open or collapsed.
/// Remembered per page for the lifetime of the circuit (a per-circuit service, like <see cref="PagePanes"/>): returning
/// to the card from within the app, groups stay as the user left them. Lost on page reload; not stored in the database.
/// </summary>
public sealed class CardFolds
{
    private readonly Dictionary<string, bool> _open = new(StringComparer.Ordinal);

    /// <summary>Whether the element is open; if never toggled, <paramref name="defaultOpen"/>.</summary>
    public bool IsOpen(string page, string item, bool defaultOpen) => _open.TryGetValue(Key(page, item), out var open) ? open : defaultOpen;

    public void Set(string page, string item, bool open) => _open[Key(page, item)] = open;

    private static string Key(string page, string item) => $"{page}|{item}";
}
