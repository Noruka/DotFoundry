namespace Fabrikam.Vehicles;

/// <summary>A service: reusable logic that actions, jobs and subscribers receive through injection.</summary>
public interface IMileageService
{
    decimal Average(IQueryable<Vehicle> vehicles);
}
