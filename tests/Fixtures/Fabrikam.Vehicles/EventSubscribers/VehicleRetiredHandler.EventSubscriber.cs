using Acme.Customers;
using DotFoundry.Events;
using DotFoundry.Tables;

namespace Fabrikam.Vehicles;

/// <summary>A listener for <see cref="VehicleRetired"/>; here the extension itself, but it could be another.</summary>
public class VehicleRetiredHandler
{
    [EventSubscriber]
    public void OnRetired(VehicleRetired retired, IDataContext data)
    {
        if (retired.CustomerNo is null) return;
        var customer = data.Query<Customer>().FirstOrDefault(c => c.No == retired.CustomerNo);
        if (customer is null) return;
        customer.LastContactAt = DateTimeOffset.UtcNow;
    }
}
