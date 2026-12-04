using DotFoundry.Pages;

namespace DotFoundry.Tables;

/// <summary>
/// Visual style of an enum value: when the field is shown as a badge (<see cref="FieldControl.Badge"/>), each value
/// gets its color. Without the attribute, <see cref="FieldStyle.Standard"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class StyleAttribute(FieldStyle style) : Attribute
{
    public FieldStyle Style { get; } = style;
}
