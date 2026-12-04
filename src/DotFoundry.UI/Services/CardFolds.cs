namespace DotFoundry.UI.Services;

/// <summary>
/// Si cada grupo de una ficha y cada subpágina plegable están abiertos o plegados.
/// Se recuerda por página mientras dura el circuito de la página (un servicio por circuito, igual que <see cref="PagePanes"/>):
/// al volver a la ficha desde la propia aplicación, los grupos se quedan como el usuario los dejó. Se pierde al recargar la página y no se guarda en la base de datos.
/// </summary>
public sealed class CardFolds
{
    private readonly Dictionary<string, bool> _open = new(StringComparer.Ordinal);

    /// <summary>Si el elemento está abierto; si nunca se ha tocado, <paramref name="defaultOpen"/>.</summary>
    public bool IsOpen(string page, string item, bool defaultOpen) => _open.TryGetValue(Key(page, item), out var open) ? open : defaultOpen;

    public void Set(string page, string item, bool open) => _open[Key(page, item)] = open;

    private static string Key(string page, string item) => $"{page}|{item}";
}
