using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

/// <summary>
/// Tasks on a board: one column per state, ordered by the BoardOrder field. Moving a task to another column validates the
/// state as the card does (a blocked task cannot be closed); "In review" holds at most 5.
/// </summary>
[Page(UsageCategory.Tasks), Caption("Task Board")]
public class TaskBoard : KanbanPage<ProjectTask>
{
    protected override void Build(KanbanBuilder<ProjectTask> board)
    {
        board.Column(t => t.State).Order(t => t.BoardOrder).Limit(TaskState.Review, 5);
        board.Title(t => t.Title).Subtitle(t => t.ProjectName);
        board.Field(t => t.Assignee);
        board.Field(t => t.DueDate);
        board.Badge(t => t.Priority);
        board.Color(t => t.Priority);
        board.CardPage<TaskCard>();
        board.FactBox<ProjectFiguresFactBox>().Link<Project>(p => p.Code, t => t.ProjectCode);
    }
}
