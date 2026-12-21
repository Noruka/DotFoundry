using DotFoundry.Metadata;
using DotFoundry.Pages;

namespace DotFoundry.UI.Services;

/// <summary>
/// Starting width of a list column that declares none. The data grid lays its table out with fixed widths filling the
/// available space, so a column without a width would get only a share of what is left and its content would be cut
/// off. With a width on every column, the table stretches the columns when there is room and becomes wider than its
/// container (and scrolls horizontally) when there is not.
/// </summary>
public static class ColumnWidths
{
    /// <summary>Narrowest column the grid lets a user drag to, and the floor of a computed width.</summary>
    public const int Min = 80;

    /// <summary>Widest computed width: longer values are cut with an ellipsis until the user widens the column.</summary>
    public const int Max = 360;

    private const double CharWidth = 7.5;

    // Titles are medium weight and often capitalized, so they take more room per character than values.
    private const double TitleCharWidth = 8.75;
    private const int CellPadding = 32;

    // Room for the sort arrow, the filter button, the cell padding and the resize handle next to the title, measured
    // on the grid so a default width never cuts its own title.
    private const int HeaderChrome = 88;

    /// <summary>Width in pixels for the column, from its title and the kind of value it shows.</summary>
    public static int Default(FieldMetadata field, PageFieldLayout column, string title)
    {
        var header = (int)Math.Ceiling(title.Length * TitleCharWidth) + HeaderChrome;
        return Math.Clamp(Math.Max(header, Content(field, column)), Min, Max);
    }

    /// <summary>The width as the grid's <c>Width</c> parameter takes it.</summary>
    public static string Css(int pixels) => $"{pixels}px";

    private static int Content(FieldMetadata field, PageFieldLayout column)
    {
        switch (FieldDisplay.Control(field, column))
        {
            case FieldControl.Rating or FieldControl.Progress or FieldControl.Slider:
                return 140;
            case FieldControl.Tags or FieldControl.MultiSelect or FieldControl.Textarea or FieldControl.RichText or FieldControl.Markdown:
                return 240;
            case FieldControl.Image or FieldControl.Color or FieldControl.Switch or FieldControl.Checkbox:
                return 96;
        }

        var type = FieldDisplay.Underlying(field);
        if (type == typeof(bool)) return 96;
        if (type == typeof(DateOnly) || type == typeof(TimeOnly)) return 120;
        if (type == typeof(DateTime) || type == typeof(DateTimeOffset)) return 180;
        if (type == typeof(Guid)) return 300;
        if (FieldDisplay.IsNumeric(type)) return 130;
        if (field.Enum is { } values)
            return Text(values.Selectable.Select(v => v.Caption.Length).DefaultIfEmpty(10).Max()) + 24;
        return Text(field.MaxLength is { } length ? Math.Min(length, 32) : 24);
    }

    private static int Text(int characters) => (int)Math.Ceiling(characters * CharWidth) + CellPadding;
}
