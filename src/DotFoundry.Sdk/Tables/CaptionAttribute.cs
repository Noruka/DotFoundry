namespace DotFoundry.Tables;

/// <summary>
/// Display text of a table, a field, a page or an enum value. It is a translation key: the text is looked up in the
/// extension's translations for the user's culture and, if there is no translation, shown as is.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property | AttributeTargets.Field, Inherited = false)]
public sealed class CaptionAttribute(string key) : Attribute
{
    public string Key { get; } = key;
}
