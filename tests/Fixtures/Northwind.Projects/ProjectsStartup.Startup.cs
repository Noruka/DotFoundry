using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Extensions;

namespace Northwind.Projects;

public sealed class ProjectsStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IWorkloadService, WorkloadService>();
}
