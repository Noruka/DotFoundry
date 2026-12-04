using DotFoundry.Extensions;

namespace Northwind.Projects;

/// <summary>
/// Version 1.1 adds each task's start (for the Gantt chart) and its board position; the upgrade fills in existing tasks
/// once per company.
/// </summary>
public sealed class ProjectsUpgrade
{
    public const string Tag = "NW-PROJECTS-PLANNING-2026-10";

    public static async Task RunAsync(UpgradeContext context)
    {
        if (await context.HasTagAsync(Tag)) return;
        var order = new Dictionary<TaskState, int>();
        foreach (var task in context.Data.Query<ProjectTask>().OrderBy(t => t.No).ToList())
        {
            task.StartDate ??= task.PlannedStart();
            task.BoardOrder = order[task.State] = order.GetValueOrDefault(task.State) + 10;
        }
        await context.Data.SaveChangesAsync(context.CancellationToken);
        await context.SetTagAsync(Tag);
    }
}
