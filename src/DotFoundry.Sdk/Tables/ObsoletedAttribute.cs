namespace DotFoundry.Tables;

/// <summary>Obsolescence state of a table or a field.</summary>
public enum ObsoleteState
{
    /// <summary>Still exists but must not be used; the UI hides it and an upgrade step moves its data.</summary>
    Pending,
    /// <summary>
    /// No longer exists in the database; the declaration is kept for one version to document the change.
    /// </summary>
    Removed,
}

/// <summary>
/// The only path for a destructive change (deleting a table or a field, changing its type or its id): first
/// <see cref="ObsoleteState.Pending"/> while the old data is still present, then <see cref="ObsoleteState.Removed"/>.
/// </summary>
/// <remarks>On a value of an extensible enum (a field), <see cref="ObsoleteState.Pending"/> removes it from dropdowns and
/// <see cref="ObsoleteState.Removed"/> keeps it only as the name of ordinals that are still stored.</remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property | AttributeTargets.Field, Inherited = false)]
public sealed class ObsoletedAttribute(ObsoleteState state, string? reason = null) : Attribute
{
    public ObsoleteState State { get; } = state;
    public string? Reason { get; } = reason;
}
