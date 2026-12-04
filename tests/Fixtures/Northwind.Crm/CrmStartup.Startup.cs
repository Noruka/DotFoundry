using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Extensions;

namespace Northwind.Crm;

public sealed class CrmStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IPipelineForecast, PipelineForecast>();
}
