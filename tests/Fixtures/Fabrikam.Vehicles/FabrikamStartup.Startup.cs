using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Extensions;

namespace Fabrikam.Vehicles;

/// <summary>Registers the extension's services (what <c>Program.cs</c> would be in an ASP.NET Core host).</summary>
public sealed class FabrikamStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IMileageService, MileageService>();
}
