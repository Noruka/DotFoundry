using BlazorBlueprint.Components;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.UI.Pages.Planning;

/// <summary>
/// A calendar appointment for <c>BbScheduler</c>: the Blueprint event plus its source row and color style.
/// <see cref="Clone"/> copies the own fields, as Blueprint requires, so the editor and dragging do not lose them.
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

/// <summary>Tailwind color utilities for an appointment or card, on the theme variables (like the diagram).</summary>
public static class PlanningStyles
{
    /// <summary>Thin stripe on the start edge of an appointment or card; null for the standard style.</summary>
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
