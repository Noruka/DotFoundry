namespace Fabrikam.Vehicles;

public sealed class MileageService : IMileageService
{
    public decimal Average(IQueryable<Vehicle> vehicles) => vehicles.Any() ? Math.Round(vehicles.Average(v => v.Mileage), 0) : 0;
}
