using DotFoundry.Tables;

namespace Northwind.Projects;

public interface IWorkloadService
{
    IReadOnlyList<AssigneeLoad> OpenHoursByAssignee(IDataContext data);
}

public sealed record AssigneeLoad(string Assignee, decimal Hours);
