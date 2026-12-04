namespace DotFoundry.Tables;

/// <summary>
/// Texto visible de una tabla, un campo, una página o un valor de enumeración. Es una clave de recursos: cuando llegue
/// i18n se busca en los .resx de la extensión para la cultura del usuario y, si no hay traducción, se muestra tal cual.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property | AttributeTargets.Field, Inherited = false)]
public sealed class CaptionAttribute(string key) : Attribute
{
    public string Key { get; } = key;
}
