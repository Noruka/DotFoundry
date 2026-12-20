using DotFoundry.Notifications;
using DotFoundry.Tables;

namespace Northwind.Projects;

/// <summary>"Raise the budget" on the over-budget notice: the project's budget becomes the sum of its task estimates.</summary>
public class RaiseBudgetToEstimates : INotificationHandler
{
    /// <summary>The id of the notice, for "Don't show again".</summary>
    public const string NoticeId = "northwind.projects:estimates-over-budget";

    public async Task RunAsync(NotificationHandlerContext context)
    {
        if (await context.RecordAsync<Project>() is not { } project) return;
        project.BudgetHours = context.Data.Query<ProjectTask>().Where(t => t.ProjectCode == project.Code).Sum(t => t.EstimateHours);
    }
}
