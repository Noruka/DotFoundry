namespace DotFoundry.UI.Shared;

/// <summary>Where the changes made on a page are, as <see cref="SaveStateBadge"/> shows it.</summary>
public enum SaveState
{
    /// <summary>Nothing was changed.</summary>
    None,
    /// <summary>There are accepted changes not written yet.</summary>
    Pending,
    Saving,
    Saved,
    /// <summary>The last write was rejected, or a field has an error.</summary>
    Error,
}
