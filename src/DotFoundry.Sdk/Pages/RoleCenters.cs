namespace DotFoundry.Pages;

/// <summary>
/// Home page of a profile: a grid of widgets (cues, lists, charts and links) that the extension declares with a default
/// layout and that each user can rearrange. It is identified by its full type name; there are no numeric ids. A
/// <see cref="ProfileAttribute"/> on the class creates its profile at startup.
/// </summary>
public abstract class RoleCenter
{
    protected abstract void Build(RoleCenterBuilder roleCenter);

    /// <summary>Runs <c>Build</c> and returns the default layout; called by the metadata compiler.</summary>
    public RoleCenterLayout BuildLayout()
    {
        var builder = new RoleCenterBuilder();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>
/// Profile: a code, a name and the Role Center it opens. Each user has an assigned profile (otherwise, the default
/// profile). The rows are created in <c>dotfoundry.profile</c> the first time the extension is seen; after that the
/// administrator edits them from the profiles list and they are not overwritten.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ProfileAttribute(string code) : Attribute
{
    /// <summary>Profile code (<c>SALES MANAGER</c>), unique in the tenant.</summary>
    public string Code { get; } = code;

    /// <summary>Display name; by default the Role Center's caption.</summary>
    public string? Caption { get; init; }

    /// <summary>Profile of users without an assigned profile. If several ask for it, the first one created wins.</summary>
    public bool IsDefault { get; init; }
}

public sealed class RoleCenterBuilder
{
    private readonly List<WidgetPlacementBuilder> _widgets = [];

    internal RoleCenterBuilder() { }

    /// <summary>Adds a widget. Without <see cref="WidgetPlacementBuilder.At"/> it is placed after the previous one, left to right.</summary>
    public WidgetPlacementBuilder Widget<TWidget>() where TWidget : Widget
    {
        var placement = new WidgetPlacementBuilder(typeof(TWidget));
        _widgets.Add(placement);
        return placement;
    }

    internal RoleCenterLayout ToLayout() => new(_widgets.Select(w => w.ToPlacement()).ToList());
}

/// <summary>Position and size of a widget in the 12-column grid; each method returns the same object for chaining.</summary>
public sealed class WidgetPlacementBuilder
{
    internal WidgetPlacementBuilder(Type widgetType) => WidgetType = widgetType;

    internal Type WidgetType { get; }
    internal int? Column { get; private set; }
    internal int? Row { get; private set; }
    internal int? ColumnSpan { get; private set; }
    internal int? RowSpan { get; private set; }

    /// <summary>Column (1 to 12) and row (from 1) where it starts; without it, it is placed after the previous widget.</summary>
    public WidgetPlacementBuilder At(int column, int row)
    {
        Column = Math.Clamp(column, 1, RoleCenterDefaults.Columns);
        Row = Math.Max(1, row);
        return this;
    }

    /// <summary>Width in columns (1 to 12) and height in rows; without it, the default size of its widget type.</summary>
    public WidgetPlacementBuilder Size(int columns, int rows)
    {
        ColumnSpan = Math.Clamp(columns, 1, RoleCenterDefaults.Columns);
        RowSpan = Math.Max(1, rows);
        return this;
    }

    internal WidgetPlacement ToPlacement() => new(WidgetType, Column, Row, ColumnSpan, RowSpan);
}

/// <summary>A widget in the default layout; the metadata compiler fills in anything missing with the widget's sizes.</summary>
public sealed record WidgetPlacement(Type WidgetType, int? Column, int? Row, int? ColumnSpan, int? RowSpan);

/// <summary>Immutable result of <c>Build</c>: the Role Center's widgets in declaration order.</summary>
public sealed record RoleCenterLayout(IReadOnlyList<WidgetPlacement> Widgets);

public static class RoleCenterDefaults
{
    /// <summary>Grid columns (the UI reduces them on medium and small screens).</summary>
    public const int Columns = 12;

    /// <summary>Height of a grid row in pixels.</summary>
    public const int RowHeight = 40;

    /// <summary>Gap between widgets in pixels.</summary>
    public const int Gap = 12;
}
