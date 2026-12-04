using DotFoundry.Events;

namespace Fabrikam.Vehicles;

/// <summary>
/// An integration event: published by whoever retires a vehicle and handled by anyone, in the same transaction.
/// </summary>
public sealed record VehicleRetired(string Plate, string? CustomerNo, decimal Mileage) : IIntegrationEvent;
