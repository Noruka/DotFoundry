using System.Reflection;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.UI.Pages.Diagrams;

/// <summary>
/// Diagram colors come from the theme variables (theme.css), never fixed values, so dark mode just works: each
/// <see cref="FieldStyle"/> maps to a variable (for an arrow's stroke) or to Tailwind utilities on that same variable
/// (a node's stripe and icon).
/// </summary>
public static class DiagramStyles
{
    /// <summary>
    /// The style of a single value: the enum member's <c>[Style]</c>, favorable for a true boolean, standard
    /// otherwise.
    /// </summary>
    public static FieldStyle StyleOf(object? value) => value switch
    {
        Enum member when !member.GetType().IsDefined(typeof(FlagsAttribute), false)
            => member.GetType().GetField(member.ToString(), BindingFlags.Public | BindingFlags.Static)?.GetCustomAttribute<StyleAttribute>()?.Style ?? FieldStyle.Standard,
        IExtensibleEnum member => member.Style,
        true => FieldStyle.Favorable,
        false => FieldStyle.Subordinate,
        _ => FieldStyle.Standard,
    };

    /// <summary>
    /// A stroke color (a CSS expression with the theme variable); null for standard, which uses the default link
    /// color.
    /// </summary>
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

    /// <summary>Tailwind utilities for a node's colored border stripe (on the theme variable).</summary>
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

    /// <summary>Tailwind utilities for a node's icon color.</summary>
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

    /// <summary>Node width as a Tailwind utility.</summary>
    public static string Width(DiagramNodeSize size) => size switch
    {
        DiagramNodeSize.Compact => "w-48",
        DiagramNodeSize.Wide => "w-80",
        _ => "w-64",
    };

    /// <summary>Item utilities for the node's shape (the Item variant sets the border).</summary>
    public static string Shape(DiagramNodeShape shape) => shape switch
    {
        DiagramNodeShape.Rounded => "bg-card text-card-foreground shadow-sm rounded-2xl",
        DiagramNodeShape.Plain => "bg-muted text-foreground",
        _ => "bg-card text-card-foreground shadow-sm",
    };
}
