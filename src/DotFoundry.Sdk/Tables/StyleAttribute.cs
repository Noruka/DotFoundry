using DotFoundry.Pages;

namespace DotFoundry.Tables;

/// <summary>
/// Estilo visual de un valor de enumeración: cuando el campo se muestra como
/// insignia (<see cref="FieldControl.Badge"/>), cada valor sale con su color. Sin atributo, <see cref="FieldStyle.Standard"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class StyleAttribute(FieldStyle style) : Attribute
{
    public FieldStyle Style { get; } = style;
}
