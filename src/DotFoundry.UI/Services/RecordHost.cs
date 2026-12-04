namespace DotFoundry.UI.Services;

/// <summary>
/// The record of the card containing a subpage (a document's lines), which the card cascades to its embedded
/// <c>ListView</c>s. The header saves its changes (and is inserted if new) as soon as the subpage needs it: before
/// adding or editing a line, running a subpage action or opening a line's card.
/// </summary>
public sealed class RecordHost(Func<Task<bool>> ensureSaved)
{
    /// <summary>
    /// Saves the header's pending changes; false if that failed (the card already shows why) and the subpage stops.
    /// </summary>
    public Task<bool> EnsureSavedAsync() => ensureSaved();
}
