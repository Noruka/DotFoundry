using DotFoundry.Jobs;

namespace Fabrikam.Vehicles;

/// <summary>
/// A job declared by the extension: with <c>Cron</c>, installation creates one job queue entry per company (daily at
/// 03:00 UTC, with three attempts five minutes apart) that the administrator then schedules; it can also be enqueued
/// by hand with <see cref="IJobScheduler"/>. Adds the <c>km</c> parameter's kilometers (or 100) to each vehicle in
/// service.
/// </summary>
[Job("add-daily-mileage", Caption = "Add daily mileage", Cron = "0 3 * * *", MaxAttempts = 3, RerunDelaySeconds = 300)]
[JobParameter("km", Description = "Kilometres added to each vehicle in service (100 if empty).")]
public sealed class AddDailyMileageJob : IJob
{
    public async Task RunAsync(JobContext context)
    {
        var km = decimal.TryParse(context.Parameter("km"), out var value) ? value : 100m;
        foreach (var vehicle in context.Data.Query<Vehicle>().Where(v => v.InServiceSince != null))
            vehicle.Mileage += km;
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }
}
