using System.Reflection;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.UI.Pages.Diagrams;

/// <summary>
/// Los colores del diagrama salen de las variables del tema (theme.css), nunca de valores fijos, así el modo oscuro
/// funciona sin más: cada <see cref="FieldStyle"/> se traduce a una variable (para el trazo de una
/// flecha) o a utilidades de Tailwind sobre esa misma variable (la franja y el icono de un nodo).
/// </summary>
public static class DiagramStyles
{
    /// <summary>El estilo de un valor suelto: el <c>[Style]</c> del miembro del enumerado, favorable si es un booleano cierto, estándar si no.</summary>
    public static FieldStyle StyleOf(object? value) => value switch
    {
        Enum member when !member.GetType().IsDefined(typeof(FlagsAttribute), false)
            => member.GetType().GetField(member.ToString(), BindingFlags.Public | BindingFlags.Static)?.GetCustomAttribute<StyleAttribute>()?.Style ?? FieldStyle.Standard,
        IExtensibleEnum member => member.Style,
        true => FieldStyle.Favorable,
        false => FieldStyle.Subordinate,
        _ => FieldStyle.Standard,
    };

    /// <summary>El color de un trazo (una expresión CSS con la variable del tema); null para el estándar, que usa el color por defecto de los enlaces.</summary>
    public static string? Color(FieldStyle style) => style switch
    {
        FieldStyle.StandardAccent or FieldStyle.Strong => "var(--primary)",
        FieldStyle.Favorable => "var(--alert-success)",
        FieldStyle.Unfavorable => "var(--destructive)",
        FieldStyle.Attention => "var(--alert-warning)",
        FieldStyle.Ambiguous => "var(--alert-info)",
        FieldStyle.Subordinate => "var(--muted-foreground)",
        _ => null,
    };

    /// <summary>Utilidades de Tailwind para la franja de color del borde de un nodo (sobre la variable del tema).</summary>
    public static string? AccentBorder(FieldStyle style) => style switch
    {
        FieldStyle.StandardAccent or FieldStyle.Strong => "border-s-4 border-s-primary",
        FieldStyle.Favorable => "border-s-4 border-s-[var(--alert-success)]",
        FieldStyle.Unfavorable => "border-s-4 border-s-destructive",
        FieldStyle.Attention => "border-s-4 border-s-[var(--alert-warning)]",
        FieldStyle.Ambiguous => "border-s-4 border-s-[var(--alert-info)]",
        FieldStyle.Subordinate => "border-s-4 border-s-muted-foreground",
        _ => null,
    };

    /// <summary>Utilidades de Tailwind para el color del icono de un nodo.</summary>
    public static string? AccentIcon(FieldStyle style) => style switch
    {
        FieldStyle.StandardAccent or FieldStyle.Strong => "text-primary",
        FieldStyle.Favorable => "text-[var(--alert-success)]",
        FieldStyle.Unfavorable => "text-destructive",
        FieldStyle.Attention => "text-[var(--alert-warning)]",
        FieldStyle.Ambiguous => "text-[var(--alert-info)]",
        FieldStyle.Subordinate => "text-muted-foreground",
        _ => null,
    };

    /// <summary>Anchura del nodo como utilidad de Tailwind.</summary>
    public static string Width(DiagramNodeSize size) => size switch
    {
        DiagramNodeSize.Compact => "w-48",
        DiagramNodeSize.Wide => "w-80",
        _ => "w-64",
    };

    /// <summary>Utilidades del Item según la forma del nodo (el borde lo pone la variante del Item).</summary>
    public static string Shape(DiagramNodeShape shape) => shape switch
    {
        DiagramNodeShape.Rounded => "bg-card text-card-foreground shadow-sm rounded-2xl",
        DiagramNodeShape.Plain => "bg-muted text-foreground",
        _ => "bg-card text-card-foreground shadow-sm",
    };
}
