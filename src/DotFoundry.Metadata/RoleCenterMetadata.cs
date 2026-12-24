using DotFoundry.Globalization;
using DotFoundry.Pages;

namespace DotFoundry.Metadata;

/// <summary>A catalog widget: its type, the table it reads (null for link widgets) and what it declared in <c>Build</c>.</summary>
public sealed record WidgetMetadata(
    Type ClrType,
    string Name,
    string Caption,
    WidgetKind Kind,
    TableMetadata? Table,
    ExtensionMetadata Extension,
    WidgetLayout Layout)
{
    private readonly string _caption = Caption;

    /// <summary>The caption in the user's language (<see cref="Translations"/>); <see cref="SourceCaption"/> is the one in code.</summary>
    public string Caption { get => Translations.Of(ClrType.Assembly, _caption); init => _caption = value; }

    /// <summary>The caption in code, in English: the key for translations and addresses.</summary>
    public string SourceCaption => _caption;
}

/// <summary>A widget placed on a Role Center, with complete position and size.</summary>
public sealed record RoleCenterWidget(WidgetMetadata Widget, int Column, int Row, int ColumnSpan, int RowSpan);

/// <summary>A Role Center: its default layout and, if declared, the profile that opens it.</summary>
public sealed record RoleCenterMetadata(
    Type ClrType,
    string Name,
    string Caption,
    ExtensionMetadata Extension,
    IReadOnlyList<RoleCenterWidget> Widgets,
    ProfileAttribute? Profile)
{
    private readonly string _caption = Caption;

    /// <summary>The caption in the user's language (<see cref="Translations"/>); <see cref="SourceCaption"/> is the one in code.</summary>
    public string Caption { get => Translations.Of(ClrType.Assembly, _caption); init => _caption = value; }

    /// <summary>The caption in code, in English: the key for translations and addresses.</summary>
    public string SourceCaption => _caption;
}
