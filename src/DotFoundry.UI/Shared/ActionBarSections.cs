namespace DotFoundry.UI.Shared;

/// <summary>
/// The groups of an action bar, in order, and which ones are visible. A group gets a leading separator only if another
/// visible group precedes it, so a bar never starts with a separator nor renders two in a row when a group ends up
/// empty (no permission, no selection, no allowed actions). The order is the declared position (<see cref="Add"/>)
/// and, for equal positions, registration order: a child component (PageActions) registers later than its page's
/// groups, so position cannot rely on creation order.
/// </summary>
public sealed class ActionBarSections
{
    private readonly List<object> _order = [];
    private readonly Dictionary<object, (int Position, bool Visible)> _sections = [];

    /// <summary>Currently visible groups.</summary>
    public int VisibleCount => _sections.Count(pair => pair.Value.Visible);

    /// <summary>Registers a group at its position (for equal positions, after those already registered).</summary>
    public void Add(object section, bool visible, int position = 0)
    {
        if (_sections.ContainsKey(section)) return;
        var index = _order.Count;
        while (index > 0 && _sections[_order[index - 1]].Position > position) index--;
        _order.Insert(index, section);
        _sections[section] = (position, visible);
    }

    /// <summary>Changes a group's visibility (and position); returns true if anything changed.</summary>
    public bool Set(object section, bool visible, int position = 0)
    {
        if (!_sections.TryGetValue(section, out var current))
        {
            Add(section, visible, position);
            return true;
        }
        if (current.Visible == visible && current.Position == position) return false;
        if (current.Position != position)
        {
            _order.Remove(section);
            _sections.Remove(section);
            Add(section, visible, position);
            return true;
        }
        _sections[section] = (position, visible);
        return true;
    }

    /// <summary>Removes a group; returns true if it was registered.</summary>
    public bool Remove(object section)
    {
        if (!_sections.Remove(section)) return false;
        _order.Remove(section);
        return true;
    }

    /// <summary>
    /// Whether the group must render a leading separator: it is visible and another visible group precedes it.
    /// </summary>
    public bool NeedsSeparator(object section)
    {
        if (!_sections.TryGetValue(section, out var current) || !current.Visible) return false;
        foreach (var other in _order)
        {
            if (ReferenceEquals(other, section)) return false;
            if (_sections[other].Visible) return true;
        }
        return false;
    }
}
