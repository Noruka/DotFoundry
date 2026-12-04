namespace DotFoundry.UI.Shared;

/// <summary>
/// Los grupos de una barra de acciones, en su orden, y cuáles están visibles. Un grupo lleva separador delante solo
/// si hay otro visible antes que él, así una barra nunca empieza por un separador ni pinta dos seguidos cuando un
/// grupo se queda vacío (sin permiso, sin selección, sin acciones permitidas). El orden es el de la posición declarada
/// (<see cref="Add"/>) y, a igual posición, el de registro: un componente hijo (PageActions) se registra más tarde que
/// los grupos de su página, por eso la posición no puede fiarse del orden de creación.
/// </summary>
public sealed class ActionBarSections
{
    private readonly List<object> _order = [];
    private readonly Dictionary<object, (int Position, bool Visible)> _sections = [];

    /// <summary>Grupos visibles ahora mismo.</summary>
    public int VisibleCount => _sections.Count(pair => pair.Value.Visible);

    /// <summary>Registra un grupo en su posición (a igual posición, detrás de los ya registrados).</summary>
    public void Add(object section, bool visible, int position = 0)
    {
        if (_sections.ContainsKey(section)) return;
        var index = _order.Count;
        while (index > 0 && _sections[_order[index - 1]].Position > position) index--;
        _order.Insert(index, section);
        _sections[section] = (position, visible);
    }

    /// <summary>Cambia la visibilidad (y la posición) de un grupo; devuelve true si cambió algo.</summary>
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

    /// <summary>Quita un grupo; devuelve true si estaba registrado.</summary>
    public bool Remove(object section)
    {
        if (!_sections.Remove(section)) return false;
        _order.Remove(section);
        return true;
    }

    /// <summary>Si el grupo debe pintar un separador delante: es visible y hay otro grupo visible antes que él.</summary>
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
