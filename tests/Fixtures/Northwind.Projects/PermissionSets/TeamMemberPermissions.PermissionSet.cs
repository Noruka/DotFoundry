using DotFoundry.Security;

namespace Northwind.Projects;

[PermissionSet("NW-PROJECTS-TEAM", "Northwind Projects: team member")]
public sealed class TeamMemberPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions
        .Table<Project>(TablePermission.Read)
        .Table<ProjectTask>(TablePermission.Read | TablePermission.Modify)
        .Table<TaskDependency>(TablePermission.Read)
        .Table<TimeEntry>(TablePermission.All)
        .Table<TimeJournalBatch>(TablePermission.Read | TablePermission.Insert)
        .Table<TimeJournalLine>(TablePermission.All)
        .Page<TaskList>().Page<TaskCard>().Page<TimesheetList>().Page<TaskTimePart>().Page<ProjectList>().Page<ProjectCard>()
        .Page<ProjectTasksPart>().Page<ProjectTimePart>().Page<ProjectFiguresFactBox>().Page<TaskDependencyDiagram>()
        .Page<TimeJournal>().Page<TimeJournalBatchList>();
}
