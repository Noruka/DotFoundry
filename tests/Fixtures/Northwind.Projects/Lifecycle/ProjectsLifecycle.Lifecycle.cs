using DotFoundry.Extensions;

namespace Northwind.Projects;

public sealed class ProjectsLifecycle : ExtensionLifecycle
{
    public override Task OnUpgradePerCompanyAsync(UpgradeContext context) => ProjectsUpgrade.RunAsync(context);

    public override async Task OnInstallPerCompanyAsync(LifecycleContext context)
    {
        if (context.Data.Query<Project>().Any()) return;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        context.Data.Add(new Project { Code = "WEB-2026", Name = "Website relaunch", Status = ProjectStatus.Active, Manager = "Ana", Client = "Northwind Traders Europe", StartDate = today.AddDays(-20), EndDate = today.AddDays(40), BudgetHours = 320, Color = "#2563eb" });
        context.Data.Add(new Project { Code = "APP-MOBILE", Name = "Mobile app", Status = ProjectStatus.Planning, Manager = "Luis", BudgetHours = 600, Color = "#16a34a" });
        await context.Data.SaveChangesAsync(context.CancellationToken);

        var design = new ProjectTask { ProjectCode = "WEB-2026", Title = "Design system", Assignee = "Eva", DueDate = today.AddDays(-2), EstimateHours = 40, Priority = TaskPriority.High };
        design.MoveTo(TaskState.Done);
        var pages = new ProjectTask { ProjectCode = "WEB-2026", Title = "Build pages", Assignee = "Marc", DueDate = today.AddDays(10), EstimateHours = 120, PercentComplete = 30 };
        pages.MoveTo(TaskState.InProgress);
        var content = new ProjectTask { ProjectCode = "WEB-2026", Title = "Migrate content", Assignee = "Eva", DueDate = today.AddDays(18), EstimateHours = 60 };
        var launch = new ProjectTask { ProjectCode = "WEB-2026", Title = "Launch", Assignee = "Ana", DueDate = today.AddDays(40), EstimateHours = 8, Priority = TaskPriority.Critical };
        var order = 0;
        foreach (var task in new[] { design, pages, content, launch })
        {
            task.StartDate = task.PlannedStart();
            task.BoardOrder = order += 10;
            context.Data.Add(task);
        }
        await context.Data.SaveChangesAsync(context.CancellationToken);

        context.Data.Add(new TaskDependency { FromTaskNo = design.No, ToTaskNo = pages.No });
        context.Data.Add(new TaskDependency { FromTaskNo = pages.No, ToTaskNo = launch.No });
        context.Data.Add(new TaskDependency { FromTaskNo = content.No, ToTaskNo = launch.No, Kind = DependencyKind.Blocks });
        context.Data.Add(new TimeEntry { ProjectCode = "WEB-2026", TaskNo = design.No, Date = today.AddDays(-5), Hours = 6, Person = "Eva", Description = "Tokens and components" });
        context.Data.Add(new TimeEntry { ProjectCode = "WEB-2026", TaskNo = pages.No, Date = today.AddDays(-1), Hours = 7.5m, Person = "Marc", Description = "Home and pricing" });
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }
}
