using DotFoundry.Tables;

namespace Northwind.Projects;

/// <summary>Remaining hours per person: estimate minus hours already logged, over open tasks.</summary>
public sealed class WorkloadService : IWorkloadService
{
    public IReadOnlyList<AssigneeLoad> OpenHoursByAssignee(IDataContext data)
    {
        var open = data.Query<ProjectTask>().Where(t => t.State != TaskState.Done && t.Assignee != null)
            .Select(t => new { t.No, t.Assignee, t.EstimateHours }).ToList();
        var logged = data.Query<TimeEntry>().Where(e => e.TaskNo != null).GroupBy(e => e.TaskNo).Select(g => new { TaskNo = g.Key, Hours = g.Sum(e => e.Hours) })
            .ToDictionary(x => x.TaskNo!.Value, x => x.Hours);
        return open.GroupBy(t => t.Assignee!)
            .Select(g => new AssigneeLoad(g.Key, g.Sum(t => Math.Max(0, t.EstimateHours - logged.GetValueOrDefault(t.No)))))
            .OrderByDescending(l => l.Hours).ToList();
    }
}
