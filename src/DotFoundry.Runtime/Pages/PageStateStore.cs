using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Pages;

/// <summary>
/// The state of the pages open in a circuit: the <see cref="PageStateAttribute"/> properties of each page class, copied
/// to each new instance (triggers, actions, conditions, <c>IAfterGetRecord</c>) and saved after each trigger and action.
/// It resets when the page opens (<see cref="IOnOpenPage"/>). Per circuit and per page class: two tabs are two circuits.
/// </summary>
public sealed class PageStateStore
{
    private readonly Dictionary<Type, Dictionary<string, object?>> _state = [];

    /// <summary>The page's saved state, or null if there is none yet.</summary>
    public IReadOnlyDictionary<string, object?>? Find(Type page) => _state.GetValueOrDefault(page);

    /// <summary>Forgets the page's state (when it is opened again).</summary>
    public void Reset(Type page) => _state.Remove(page);

    /// <summary>Applies the saved state to a new instance of the page.</summary>
    public void Restore(object instance)
    {
        if (Find(instance.GetType()) is { } state)
            PageConditions.Restore(instance, state);
    }

    /// <summary>Saves the instance's state after a trigger or an action.</summary>
    public void Capture(object instance)
    {
        if (instance is PageDefinition && PageConditions.StateProperties(instance.GetType()).Any())
            _state[instance.GetType()] = PageConditions.Capture(instance);
    }

    /// <summary>
    /// Attaches the state to the rows, for the <c>Visible("Method")</c> and <c>Editable("Method")</c> conditions, which are
    /// evaluated without the circuit (in the UI, with the row).
    /// </summary>
    public void Stamp(PageMetadata page, IEnumerable<TableEntity?> rows)
    {
        if (page.State.Count == 0) return;
        var state = Find(page.ClrType) ?? PageConditions.Capture(Activator.CreateInstance(page.ClrType)!);
        foreach (var row in rows)
            row?.SetPageVariable(PageConditions.StateKey(page.ClrType), state);
    }

    /// <summary>Copies the state from one row to another (the saved row the server rereads to check <c>Editable</c>).</summary>
    public static void CopyStamp(PageMetadata page, TableEntity from, TableEntity to)
    {
        if (page.State.Count > 0 && from.PageVariable(PageConditions.StateKey(page.ClrType)) is { } state)
            to.SetPageVariable(PageConditions.StateKey(page.ClrType), state);
    }
}
