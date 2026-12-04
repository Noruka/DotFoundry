using BlazorBlueprint.Components;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.UI.Pages.Planning;

/// <summary>
/// Una cita del calendario para <c>BbScheduler</c>: el evento de Blueprint más la fila de la que sale y el estilo de su
/// color. <see cref="Clone"/> copia los campos propios, como pide Blueprint, para que el editor y el arrastre no los pierdan.
/// </summary>
public sealed class PlanningEvent : SchedulerEvent
{
    public TableEntity? Entity { get; set; }

    public FieldStyle Style { get; set; }

    public override SchedulerEvent Clone()
    {
        var copy = new PlanningEvent { Entity = Entity, Style = Style };
        CopyTo(copy);
        return copy;
    }
}

/// <summary>Utilidades de Tailwind del color de una cita o una tarjeta, sobre las variables del tema (como el diagrama).</summary>
public static class PlanningStyles
{
    /// <summary>Franja fina en el borde de inicio de una cita o una tarjeta; null en el estilo estándar.</summary>
    public static string? Accent(FieldStyle style) => style switch
    {
        FieldStyle.StandardAccent or FieldStyle.Strong => "border-s-2 border-s-primary ps-1.5",
        FieldStyle.Favorable => "border-s-2 border-s-[var(--alert-success)] ps-1.5",
        FieldStyle.Unfavorable => "border-s-2 border-s-destructive ps-1.5",
        FieldStyle.Attention => "border-s-2 border-s-[var(--alert-warning)] ps-1.5",
        FieldStyle.Ambiguous => "border-s-2 border-s-[var(--alert-info)] ps-1.5",
        FieldStyle.Subordinate => "border-s-2 border-s-muted-foreground ps-1.5",
        _ => null,
    };
}
