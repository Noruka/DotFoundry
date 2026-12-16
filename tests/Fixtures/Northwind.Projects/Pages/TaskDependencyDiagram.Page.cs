using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

/// <summary>Tasks as a diagram: nodes colored by state and arrows for dependencies, which are created by dragging.</summary>
[Page(UsageCategory.ReportsAndAnalysis), Caption("Task Dependencies")]
public class TaskDependencyDiagram : DiagramPage<ProjectTask>
{
    protected override void Build(DiagramBuilder<ProjectTask> diagram)
    {
        diagram.Title(t => t.Title);
        diagram.Subtitle(t => t.ProjectName);
        diagram.Icon(Icon.SquareCheckBig);
        diagram.Badge(t => t.State);
        diagram.Accent(t => t.State);
        diagram.Field(t => t.Assignee);
        diagram.Field(t => t.DueDate);
        diagram.NodeSize(DiagramNodeSize.Wide);
        diagram.Links<TaskDependency>(d => d.FromTaskNo, d => d.ToTaskNo)
            .Label<TaskDependency, DependencyKind>(d => d.Kind)
            .Style<TaskDependency, DependencyKind>(d => d.Kind)
            .Line(DiagramLine.Curved)
            .Arrows(DiagramArrows.Forward);
        diagram.CardPage<TaskCard>();
        diagram.OrderBy(t => t.No);
        diagram.Arrangement(DiagramArrangement.Layered);
        diagram.Direction(DiagramDirection.LeftToRight);
        diagram.Editable(create: true, delete: true);
        diagram.MaxNodes(150);
    }
}
