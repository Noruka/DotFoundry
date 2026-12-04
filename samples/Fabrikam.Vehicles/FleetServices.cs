using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Events;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Fabrikam.Vehicles;

/// <summary>Un servicio: lógica reutilizable que acciones, jobs y suscriptores reciben por inyección.</summary>
public interface IMileageService
{
    decimal Average(IQueryable<Vehicle> vehicles);
}

public sealed class MileageService : IMileageService
{
    public decimal Average(IQueryable<Vehicle> vehicles) => vehicles.Any() ? Math.Round(vehicles.Average(v => v.Mileage), 0) : 0;
}

/// <summary>Registra los servicios de la extensión (lo que en un host ASP.NET Core sería <c>Program.cs</c>).</summary>
public sealed class FabrikamStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IMileageService, MileageService>();
}

/// <summary>Acciones que reciben servicios: los propios de la extensión y los de la plataforma (<see cref="IEventPublisher"/>).</summary>
[ExtendsPage(typeof(VehicleList))]
public class VehicleFleetActions
{
    [PageAction("Average mileage", Icon = "gauge", Area = ActionArea.Reports)]
    public void AverageMileage(ActionContext<Vehicle> context, IMileageService mileage)
        => context.Message(T("Average mileage: {0:N0} km.", mileage.Average(context.Data.Query<Vehicle>())));

    /// <summary>Retira los vehículos seleccionados publicando un evento de integración por cada uno.</summary>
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
/// Un job declarado desde la extensión: con <c>Cron</c> la instalación crea en la cola de trabajos una entrada por empresa
/// (cada día a las 03:00 UTC, con tres intentos separados cinco minutos) que después programa el administrador; también se
/// encola a mano con <see cref="IJobScheduler"/>. Suma a cada vehículo en servicio los kilómetros del parámetro <c>km</c> (o 100).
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
