using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Extensions;

namespace Northwind.Bookings;

public sealed class BookingsStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IAvailability, Availability>();
}
