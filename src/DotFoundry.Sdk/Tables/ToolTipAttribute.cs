namespace DotFoundry.Tables;

/// <summary>
/// A short explanation of a field: what it holds or what it is for. It shows when the pointer rests on the field's caption
/// on a card and on its column header in a list, on every page that shows the field; a page replaces it with
/// <c>ToolTip(…)</c>. It is a translation key, like <see cref="CaptionAttribute"/>. API pages publish it as the property's
/// description in <c>$metadata</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class ToolTipAttribute(string text) : Attribute
{
    public string Text { get; } = text;
}
