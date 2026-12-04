using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

[Caption("Active projects")]
public class ActiveProjectsCue : CueWidget<Project>
{
    protected override void Build(CueBuilder<Project> cue) => cue
        .Where(p => p.Status, FilterOperator.Equals, ProjectStatus.Active).Icon("folder-kanban").Description("In progress").OpensPage<ProjectList>();
}
