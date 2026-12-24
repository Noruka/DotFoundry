namespace DotFoundry.UI.Services;

/// <summary>
/// Reloads the open page with its subpages (its refresh button, an action of the card), and lets the shell work with the
/// page around something it runs outside it (a notice's button): first the page writes its pending changes, so the code
/// sees them; afterwards it reloads its data.
/// </summary>
public sealed class PageRefresh
{
    /// <summary>Raised to write pending changes; a listener returns false if something stays unwritten.</summary>
    public event Func<Task<bool>>? SaveRequested;

    /// <summary>Raised to reload the page's data.</summary>
    public event Func<Task>? Requested;

    /// <summary>Writes the open page's pending changes; false if the page could not write them (it shows why).</summary>
    public async Task<bool> SaveAsync()
    {
        if (SaveRequested is not { } requested) return true;
        foreach (var listener in requested.GetInvocationList().Cast<Func<Task<bool>>>())
            if (!await listener()) return false;
        return true;
    }

    /// <summary>Reloads the page's data: the card first, then its subpages, in the order they were created.</summary>
    public async Task RequestAsync()
    {
        if (Requested is not { } requested) return;
        foreach (var listener in requested.GetInvocationList().Cast<Func<Task>>())
        {
            // Reloading the card may have removed a subpage.
            if (Requested?.GetInvocationList().Contains(listener) == true)
                await listener();
        }
    }
}
