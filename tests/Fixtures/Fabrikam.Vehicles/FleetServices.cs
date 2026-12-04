using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Events;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Fabrikam.Vehicles;

/// <summary>A service: reusable logic that actions, jobs and subscribers receive through injection.</summary>
public interface IMileageService
{
    decimal Average(IQueryable<Vehicle> vehicles);
}

public sealed class MileageService : IMileageService
{
    public decimal Average(IQueryable<Vehicle> vehicles) => vehicles.Any() ? Math.Round(vehicles.Average(v => v.Mileage), 0) : 0;
}

/// <summary>Registers the extension's services (what <c>Program.cs</c> would be in an ASP.NET Core host).</summary>
public sealed class FabrikamStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IMileageService, MileageService>();
}

/// <summary>
/// Actions that receive services: the extension's own and the platform's (<see cref="IEventPublisher"/>).
/// </summary>
[ExtendsPage(typeof(VehicleList))]
public class VehicleFleetActions
{
    [PageAction("Average mileage", Icon = "gauge", Area = ActionArea.Reports)]
    public void AverageMileage(ActionContext<Vehicle> context, IMileageService mileage)
        => context.Message(T("Average mileage: {0:N0} km.", mileage.Average(context.Data.Query<Vehicle>())));

    /// <summary>Retires the selected vehicles, publishing an integration event for each.</summary>
    [PageAction("Retire", Icon = "archive", Confirm = "Retire {count} vehicle(s)?", Destructive = true, Permission = "Delete")]
    public async Task Retire(IQueryable<Vehicle> selected, ActionContext<Vehicle> context, IEventPublisher events)
    {
        foreach (var vehicle in selected.ToList())
        {
            await events.PublishAsync(new VehicleRetired(vehicle.Plate, vehicle.CustomerNo, vehicle.Mileage), context.CancellationToken);
            context.Data.Remove(vehicle);
        }
    }
}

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
